using System.ComponentModel;
using System.Runtime.InteropServices;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.CaptureHelper;

internal interface IPacketCaptureSource
{
    void Run(DirectCapture capture, CancellationToken cancellation);
}

internal sealed class CaptureFailure(CaptureState state) : Exception
{
    internal CaptureState State { get; } = state;
}

// Win64 evntrace.h and evntcons.h. Only fields read or written by the consumer are named.
internal sealed unsafe class EtwCapture : IPacketCaptureSource
{
    internal const string Name = "HongxueCompanion.PassiveCapture.2A.37e25a0a";
    static readonly Guid SessionId = new("37e25a0a-98a7-471b-a3e9-fda62b2bb96d");
    static readonly Guid Provider = new("2ed6006e-4729-4609-b423-3ee7bcd678ef");
    const uint Query = 0, Stop = 1, Flush = 3, NotFound = 4201;

    [StructLayout(LayoutKind.Explicit, Size = 120 + 4096)]
    internal struct Properties
    {
        [FieldOffset(0)] public uint Bytes;
        [FieldOffset(8)] public ulong HistoricalContext;
        [FieldOffset(24)] public Guid Id;
        [FieldOffset(40)] public uint Clock;
        [FieldOffset(44)] public uint Flags;
        [FieldOffset(48)] public uint BufferKb;
        [FieldOffset(52)] public uint Min;
        [FieldOffset(56)] public uint Max;
        [FieldOffset(64)] public uint Mode;
        [FieldOffset(68)] public uint Timer;
        [FieldOffset(88)] public uint Lost;
        [FieldOffset(100)] public uint LostBuffers;
        [FieldOffset(116)] public uint NameOffset;
    }

    [StructLayout(LayoutKind.Explicit, Size = 448)]
    internal struct Logfile
    {
        [FieldOffset(8)] public char* Name;
        [FieldOffset(28)] public uint Mode;
        [FieldOffset(424)] public nint Callback;
    }

    [StructLayout(LayoutKind.Explicit, Size = 112)]
    internal struct Record
    {
        [FieldOffset(8)] public uint Thread;
        [FieldOffset(24)] public Guid Provider;
        [FieldOffset(40)] public ushort Id;
        [FieldOffset(48)] public ulong Keywords;
        [FieldOffset(80)] public ushort Processor;
        [FieldOffset(86)] public ushort Length;
        [FieldOffset(96)] public byte* Data;
    }

    internal delegate void Callback(Record* record);
    const string Api = "advapi32.dll";
    [DllImport(Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern uint StartTraceW(out ulong handle, string name, Properties* properties);
    [DllImport(Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern uint ControlTraceW(ulong handle, string? name, Properties* properties, uint code);
    [DllImport(Api)] static extern uint EnableTraceEx2(ulong handle, in Guid id, uint command,
        byte level, ulong any, ulong all, uint timeout, nint options);
    [DllImport(Api, ExactSpelling = true, SetLastError = true)] static extern ulong OpenTraceW(Logfile* log);
    [DllImport(Api)] static extern uint ProcessTrace(ulong* handles, uint count, nint start, nint end);
    [DllImport(Api)] static extern uint CloseTrace(ulong handle);

    static Properties NewProperties() => new()
    {
        Bytes = (uint)sizeof(Properties), Id = SessionId, Clock = 1, Flags = 0x20000,
        BufferKb = 128, Min = 16, Max = 128, Mode = 0x100, Timer = 1, NameOffset = 120
    };

    static void Check(uint result, string operation)
    {
        if (result != 0) throw new Win32Exception((int)result, $"{operation}: {new Win32Exception((int)result).Message} ({result})");
    }

    static void CleanStale()
    {
        var props = NewProperties();
        props.Id = Guid.Empty; // Never accept the caller's input as proof of ownership.
        uint status = ControlTraceW(0, Name, &props, Query);
        if (status == NotFound) return;
        Check(status, "查询旧会话");
        if (props.Id != SessionId || (props.Mode & 0x100) == 0) throw new CaptureFailure(CaptureState.Busy);
        StopOwned(props.HistoricalContext);
    }

    static uint Consume(ulong handle) => ProcessTrace(&handle, 1, 0, 0);

    internal static bool HasPktMonStream()
    {
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "PktMonApi.dll"), out nint library)) return false;
        try
        {
            return NativeLibrary.TryGetExport(library, "PacketMonitorInitialize", out _) &&
                NativeLibrary.TryGetExport(library, "PacketMonitorCreateRealtimeStream", out _);
        }
        finally { NativeLibrary.Free(library); }
    }

    private static void StopOwned(ulong handle)
    {
        var props = NewProperties();
        if (ControlTraceW(handle, handle == 0 ? Name : null, &props, Stop) is not (0 or NotFound))
            throw new CaptureFailure(CaptureState.CleanupFailed);
    }

    public void Run(DirectCapture capture, CancellationToken cancellation)
    {
        using var mutex = new Mutex(true, @"Global\" + Name, out bool acquired);
        if (!acquired) throw new CaptureFailure(CaptureState.Busy);
        try
        {
            CleanStale();
            if (cancellation.IsCancellationRequested) return;
            var props = NewProperties();
            Check(StartTraceW(out var session, Name, &props), "StartTrace");
            try { Listen(session, capture, cancellation); }
            finally { StopOwned(session); }
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void Listen(ulong session, DirectCapture capture, CancellationToken cancellation)
    {
        var gate = new object();
        var fragments = new Fragments((s, body) => capture.Accept(s, body, Environment.TickCount64));
        long lastPacket = Environment.TickCount64;
        using var failed = new CancellationTokenSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, failed.Token);
        Callback callback = record =>
        {
            if (stop.IsCancellationRequested || record->Provider != Provider) return;
            try
            {
                lock (gate)
                {
                    lastPacket = Environment.TickCount64;
                    fragments.Event(record->Id, record->Keywords, record->Thread, record->Processor,
                        new ReadOnlySpan<byte>(record->Data, record->Length));
                }
            }
            catch (Exception) { failed.Cancel(); } // A managed exception cannot cross the native callback.
        };
        ulong consumer;
        fixed (char* name = Name)
        {
            var log = new Logfile { Name = name, Mode = 0x10000100, Callback = Marshal.GetFunctionPointerForDelegate(callback) };
            consumer = OpenTraceW(&log);
        }
        if (consumer == ulong.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
        Task<uint>? task = null;
        try
        {
            task = Task.Factory.StartNew(() => Consume(consumer), TaskCreationOptions.LongRunning);
            Check(EnableTraceEx2(session, in Provider, 1, 5, ulong.MaxValue, 0, 2000, 0), "NDIS");
            long loss = 0, nextQuery = 0;
            while (!stop.IsCancellationRequested)
            {
                if (task.IsCompleted) throw new CaptureFailure(CaptureState.Interrupted);
                var props = NewProperties();
                Check(ControlTraceW(session, null, &props, Flush), "Flush");
                long now = Environment.TickCount64;
                if (now >= nextQuery)
                {
                    props = NewProperties();
                    Check(ControlTraceW(session, null, &props, Query), "查询丢包计数");
                    nextQuery = now + 250;
                    long dropped = (long)props.Lost + props.LostBuffers;
                    if (loss != dropped)
                    {
                        lock (gate)
                        {
                            fragments.Reset();
                            capture.Reset(now);
                        }
                        loss = dropped;
                    }
                }
                lock (gate)
                {
                    capture.Tick(now);
                    if (!capture.HasDirectConnection) lastPacket = now;
                    if (now - lastPacket >= 15000) throw new CaptureFailure(CaptureState.Unavailable);
                }
                stop.Token.WaitHandle.WaitOne(50);
            }
            if (failed.IsCancellationRequested) throw new CaptureFailure(CaptureState.Interrupted);
        }
        finally
        {
            stop.Cancel();
            // CloseTrace can report ERROR_CTX_CLOSE_PENDING until ProcessTrace drains.
            uint result = CloseTrace(consumer);
            if (result is not (0 or 7007)) throw new CaptureFailure(CaptureState.CleanupFailed);
            task?.Wait(1500);
            GC.KeepAlive(callback);
        }
    }
}
