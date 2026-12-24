using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HongxueCompanion.Core.Services.PassiveCapture;

internal static class PipePeer
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafePipeHandle CreateFileW(string name, uint access, uint sharing,
        nint security, uint disposition, uint flags, nint template);

    internal static NamedPipeClientStream Connect(string name)
    {
        // Request only data + synchronize. GENERIC_WRITE also grants create-instance.
        var handle = CreateFileW(@"\\.\pipe\" + name, 0x100003, 0, 0, 3, 0x40110000, 0);
        if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try { return new NamedPipeClientStream(PipeDirection.InOut, true, true, handle); }
        catch { handle.Dispose(); throw; }
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    internal static bool IsExpected(PipeStream pipe, Process process, long created, string expectedPath)
    {
        bool found = pipe is NamedPipeServerStream
            ? GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid)
            : GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid);
        return found && pid == process.Id && !process.HasExited &&
            process.StartTime.ToFileTimeUtc() == created &&
            string.Equals(process.MainModule?.FileName, Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsLocalName(string name) => name.StartsWith(CaptureContract.Prefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(name.AsSpan(CaptureContract.Prefix.Length), "N", out _);
}
