using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading.Channels;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.CaptureHelper;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is ["--self-check"])
        {
            _ = EtwCapture.HasPktMonStream();
            var frame = new Envelope(1, 1, 0, new(EventKind.Status, CaptureState.Waiting));
            byte[] encoded = CaptureContract.Encode(frame);
            var decoded = await CaptureContract.ReadAsync(new MemoryStream(encoded), default);
            // Compare the wire data because decoded immutable arrays have different backing storage.
            return encoded.AsSpan().SequenceEqual(CaptureContract.Encode(decoded)) ? 0 : 1;
        }
        if (args.Length != 3 || !PipePeer.IsLocalName(args[0]) ||
            !int.TryParse(args[1], out int pid) || !long.TryParse(args[2], out long created)) return 2;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var pipe = PipePeer.Connect(args[0]);
            using var timeout = new CancellationTokenSource(5000);
            string expected = Path.Combine(AppContext.BaseDirectory, "HongxueCompanion.exe");
            if (!PipePeer.IsExpected(pipe, parent, created, expected)) return (int)CaptureState.IdentityFailed;
            byte[] command = new byte[1];
            await pipe.ReadExactlyAsync(command, timeout.Token);
            if (command[0] != CaptureContract.Start) return (int)CaptureState.IdentityFailed;
            return (int)await Capture(parent, pipe);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or OperationCanceledException or ArgumentException or Win32Exception) { return (int)CaptureState.IdentityFailed; }
    }

    private static async Task<CaptureState> Capture(Process parent, NamedPipeClientStream pipe)
    {
        using var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return CaptureState.Permission;
        _ = EtwCapture.HasPktMonStream();
        IPacketCaptureSource source = new EtwCapture();
        using var stop = new CancellationTokenSource();
        var events = Channel.CreateBounded<Envelope>(new BoundedChannelOptions(64)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
        using var capture = new DirectCapture(TcpOwners.Read, frame =>
        {
            // Never block ProcessTrace on the UI. A saturated client loses this
            // generation, not a silent subset of its events.
            if (!events.Writer.TryWrite(frame)) throw new CaptureFailure(CaptureState.Interrupted);
        });
        var reader = Task.Factory.StartNew(() => source.Run(capture, stop.Token),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var command = new byte[1];
        var control = pipe.ReadAsync(command.AsMemory(), stop.Token).AsTask();
        var parentExit = parent.WaitForExitAsync(stop.Token);
        var writer = WriteEvents();
        var done = await Task.WhenAny(reader, writer, control, parentExit);
        stop.Cancel();
        events.Writer.TryComplete();
        try
        {
            await reader;
            if (done == control && control.IsCompletedSuccessfully && control.Result == 1 &&
                command[0] != CaptureContract.Stop) return CaptureState.IdentityFailed;
            return done == control || done == parentExit ? CaptureState.Off : CaptureState.Interrupted;
        }
        catch (CaptureFailure failure) { return failure.State; }
        catch (Win32Exception error) { return error.NativeErrorCode == 5 ? CaptureState.Permission : CaptureState.Unavailable; }
        catch (UnauthorizedAccessException) { return CaptureState.Permission; }
        finally
        {
            try { await Task.WhenAll(writer, control, parentExit); }
            catch (Exception e) when (e is OperationCanceledException or IOException) { /* pipe closed */ }
        }

        async Task WriteEvents()
        {
            await foreach (var frame in events.Reader.ReadAllAsync(stop.Token))
                await pipe.WriteAsync(CaptureContract.Encode(frame), stop.Token);
        }
    }
}
