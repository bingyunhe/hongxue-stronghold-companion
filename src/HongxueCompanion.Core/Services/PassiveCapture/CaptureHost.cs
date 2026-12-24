using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace HongxueCompanion.Core.Services.PassiveCapture;

internal static class CaptureHost
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Size;
        internal nint Descriptor;
        internal int Inherit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode,
        uint instances, uint outbound, uint inbound, uint timeout, ref SecurityAttributes attributes);

    internal static NamedPipeServerStream CreatePipe(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(identity.User!,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes |
            PipeAccessRights.Synchronize, AccessControlType.Allow));
        var descriptor = GCHandle.Alloc(security.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
                { Size = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor.AddrOfPinnedObject() };
            // Duplex, overlapped, first instance only, byte mode, reject remote clients.
            var handle = CreateNamedPipeW(@"\\.\pipe\" + name, 0x40080003, 8, 1, 64, 8192, 0, ref attributes);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally { descriptor.Free(); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, nint name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref Limits limits, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on win-x64.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Limits { [FieldOffset(16)] internal uint Flags; }

    internal static SafeFileHandle CreateJob()
    {
        var handle = CreateJobObjectW(0, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf<Limits>())) return handle;
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        handle.Dispose();
        throw error;
    }

    internal static async Task<CaptureState> RunAsync(Action<Envelope> receive, CancellationToken cancellation)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "capture-helper", CaptureContract.Helper);
        string name = CaptureContract.Prefix + Guid.NewGuid().ToString("N");
        using var pipe = CreatePipe(name);
        using var parent = Process.GetCurrentProcess();
        SafeFileHandle handle;
        try { handle = CreateJob(); }
        catch (Win32Exception) { return CaptureState.JobFailed; }
        using var job = handle;
        using var child = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(path)!,
            ArgumentList = { name, parent.Id.ToString(), parent.StartTime.ToFileTimeUtc().ToString() }
        });
        if (child == null) return CaptureState.Unavailable;
        if (!AssignProcessToJobObject(job, child.SafeHandle))
        {
            pipe.Dispose();
            if (!child.HasExited) child.Kill();
            return CaptureState.JobFailed;
        }
        bool started = false;
        try
        {
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            connect.CancelAfter(5000);
            await pipe.WaitForConnectionAsync(connect.Token).ConfigureAwait(false);
            if (!PipePeer.IsExpected(pipe, child, child.StartTime.ToFileTimeUtc(), path))
                return CaptureState.IdentityFailed;
            await pipe.WriteAsync(new byte[] { CaptureContract.Start }, cancellation).ConfigureAwait(false);
            started = true;
            while (true)
                receive(await CaptureContract.ReadAsync(pipe, cancellation).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { return cancellation.IsCancellationRequested ? CaptureState.Off : CaptureState.IdentityFailed; }
        catch (IOException)
        {
            if (!started) return CaptureState.IdentityFailed;
            if (!child.WaitForExit(1000)) return CaptureState.Interrupted;
            var result = (CaptureState)child.ExitCode;
            return result is CaptureState.Permission or CaptureState.Unavailable or CaptureState.Busy or CaptureState.CleanupFailed or CaptureState.IdentityFailed
                ? result : CaptureState.Interrupted;
        }
        finally
        {
            if (started && pipe.IsConnected)
            {
                using var deadline = new CancellationTokenSource(300);
                try { await pipe.WriteAsync(new byte[] { CaptureContract.Stop }, deadline.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { /* EOF also stops capture. */ }
            }
            pipe.Dispose();
            if (!child.WaitForExit(4000)) job.Dispose();
        }
    }
}
