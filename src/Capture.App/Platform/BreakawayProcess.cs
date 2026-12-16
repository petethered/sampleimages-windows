using System.Runtime.InteropServices;
using Capture.Core;

namespace Capture.App.Platform;

/// <summary>
/// Starts a process that breaks away from this process's package: Capture.Share.exe runs with the share
/// package's identity, and a plain child would inherit it, so the app (and the Velopack hooks it later
/// starts) would too. Uses the documented desktop app breakaway policy on CreateProcess.
/// </summary>
public static partial class BreakawayProcess
{
    const int ProcThreadAttributeDesktopAppPolicy = 0x00020012;
    const uint DesktopAppBreakawayEnableProcessTree = 0x01;
    const uint ExtendedStartupInfoPresent = 0x00080000;
    const uint CreateSuspended = 0x00000004;
    const uint CreateBreakawayFromJob = 0x01000000;
    const int ErrorAccessDenied = 5;
    const int ErrorInsufficientBuffer = 122;

    /// <summary>Starts <paramref name="exe"/>; false (logged) if it couldn't.</summary>
    public static bool Start(string exe, string arguments)
    {
        if (!File.Exists(exe))
        {
            Log.Error("couldn't start {Exe}: not found", Log.Public(Path.GetFileName(exe)));
            return false;
        }
        nint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var policy = Marshal.AllocHGlobal(sizeof(uint));
        try
        {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) return Failed(exe);
            try
            {
                Marshal.WriteInt32(policy, (int)DesktopAppBreakawayEnableProcessTree);
                if (!UpdateProcThreadAttribute(list, 0, ProcThreadAttributeDesktopAppPolicy, policy, sizeof(uint), 0, 0)) return Failed(exe);
                var info = new StartupInfoEx { Cb = Marshal.SizeOf<StartupInfoEx>(), AttributeList = list };
                var commandLine = $"\"{exe}\" {arguments}".TrimEnd() + '\0';
                var directory = Path.GetDirectoryName(exe);
                // Suspended, so its identity can be checked before it runs. Out of the Share window's job too, so
                // it outlives this process; a job that forbids that refuses, and then it starts without.
                var flags = ExtendedStartupInfoPresent | CreateSuspended;
                if (!CreateProcessW(null, commandLine.ToCharArray(), 0, 0, false, flags | CreateBreakawayFromJob, 0, directory, ref info, out var process)
                    && (Marshal.GetLastPInvokeError() != ErrorAccessDenied
                        || !CreateProcessW(null, commandLine.ToCharArray(), 0, 0, false, flags, 0, directory, ref info, out process)))
                    return Failed(exe);
                try
                {
                    if (!HasPackage(process.Process))
                    {
                        ResumeThread(process.Thread);
                        return true;
                    }
                    // The breakaway didn't take: don't let it run inside the package.
                    Log.Error("{Exe} would have started inside the share package: starting it through Explorer", Log.Public(Path.GetFileName(exe)));
                    TerminateProcess(process.Process, 1);
                }
                finally
                {
                    CloseHandle(process.Process);
                    CloseHandle(process.Thread);
                }
                return ThroughExplorer(exe, arguments);
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally
        {
            Marshal.FreeHGlobal(policy);
            Marshal.FreeHGlobal(list);
        }
    }

    static bool HasPackage(nint process)
    {
        var length = 0;
        return GetPackageFullName(process, ref length, 0) == ErrorInsufficientBuffer;
    }

    /// <summary>Explorer starts it as its own child, outside our package.</summary>
    static bool ThroughExplorer(string exe, string arguments)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add(exe);
            System.Diagnostics.Process.Start(start)?.Dispose();
            if (arguments.Length > 0) Log.Warn("started {Exe} through Explorer, without its arguments", Log.Public(Path.GetFileName(exe)));
            return true;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Log.Error("couldn't start {Exe} through Explorer: {E}", Log.Public(Path.GetFileName(exe)), e);
            return false;
        }
    }

    static bool Failed(string exe)
    {
        Log.Error("couldn't start {Exe}: error {Code}", Log.Public(Path.GetFileName(exe)), Log.Public(Marshal.GetLastPInvokeError()));
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfoEx
    {
        public int Cb;
        public nint Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public nint Reserved2Ptr, StdInput, StdOutput, StdError;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nint size, nint previous, nint returnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string? application, [In, Out] char[] commandLine, nint processAttributes, nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, nint environment, string? currentDirectory,
        ref StartupInfoEx startupInfo, out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial int GetPackageFullName(nint process, ref int packageFullNameLength, nint packageFullName);

    [LibraryImport("kernel32.dll")]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);
}
