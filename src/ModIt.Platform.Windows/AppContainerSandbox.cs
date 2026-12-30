using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ModIt.Platform.Windows;

/// <summary>
/// Launches processes inside a Windows AppContainer with no capabilities (no network, no access to user files,
/// registry writes, or other processes) and inside a Job Object (killed when ModIt exits, memory-limited,
/// cannot create child processes). Only stdin/stdout/stderr pipes are inherited. See SECURITY_MODEL.md §2.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AppContainerSandbox : IProcessSandbox
{
    public bool IsAvailable => OperatingSystem.IsWindowsVersionAtLeast(10);

    public ISandboxedProcess Start(SandboxSpec spec)
    {
        // Windows refuses a profile (E_UNEXPECTED) that another process is setting up at the same moment, so starts of the
        // same plugin take turns, across every ModIt process of this user.
        using var turn = new Mutex(false, $@"Local\{Sanitize(spec.ProfileName)}.start");
        var mine = false;
        try
        {
            try
            {
                mine = turn.WaitOne(TimeSpan.FromSeconds(10)); // after that, try anyway: at worst this start fails and says so
            }
            catch (AbandonedMutexException)
            {
                mine = true; // the process that had it ended
            }

            return StartNow(spec);
        }
        finally
        {
            if (mine)
            {
                turn.ReleaseMutex();
            }
        }
    }

    private static SandboxedProcess StartNow(SandboxSpec spec)
    {
        var sid = AppContainerSid(spec.ProfileName);
        foreach (var path in spec.ReadOnlyPaths)
        {
            Grant(path, sid, FileSystemRights.ReadAndExecute);
        }

        foreach (var path in spec.ReadWritePaths)
        {
            Directory.CreateDirectory(path);
            Grant(path, sid, FileSystemRights.Modify);
        }

        return Launch(spec, sid);
    }

    /// <summary>Creates (or reuses) the AppContainer profile and returns its SID.</summary>
    internal static SecurityIdentifier AppContainerSid(string profileName)
    {
        var name = Sanitize(profileName);
        var hr = Native.CreateAppContainerProfile(name, name, "ModIt plugin sandbox", IntPtr.Zero, 0, out var sidPtr);
        if (hr == unchecked((int)0x800700B7)) // HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS)
        {
            hr = Native.DeriveAppContainerSidFromAppContainerName(name, out sidPtr);
        }

        if (hr != 0)
        {
            throw new Win32Exception(hr, $"Could not create the AppContainer profile '{name}' (HRESULT 0x{hr:X8}).");
        }

        try
        {
            return new SecurityIdentifier(sidPtr);
        }
        finally
        {
            Native.FreeSid(sidPtr);
        }
    }

    /// <summary>Removes the AppContainer profile (used when a plugin is uninstalled).</summary>
    public static void DeleteProfile(string profileName) => Native.DeleteAppContainerProfile(Sanitize(profileName));

    private static string Sanitize(string profileName)
    {
        var sb = new StringBuilder("ModIt.");
        foreach (var ch in profileName)
        {
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' ? ch : '_');
        }

        return sb.Length > 64 ? sb.ToString(0, 64) : sb.ToString();
    }

    private static void Grant(string path, SecurityIdentifier sid, FileSystemRights rights)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists)
        {
            throw new DirectoryNotFoundException($"Sandbox grant target does not exist: {path}");
        }

        var acl = info.GetAccessControl();
        var rule = new FileSystemAccessRule(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow);
        acl.AddAccessRule(rule);
        info.SetAccessControl(acl);
    }

    private static unsafe SandboxedProcess Launch(SandboxSpec spec, SecurityIdentifier sid)
    {
        // stdio pipes: child ends inheritable, parent ends not.
        CreatePipePair(out var stdinRead, out var stdinWrite, parentReads: false);
        CreatePipePair(out var stdoutWrite, out var stdoutRead, parentReads: true);
        CreatePipePair(out var stderrWrite, out var stderrRead, parentReads: true);

        var sidBytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(sidBytes, 0);
        var job = IntPtr.Zero;
        var attributeList = IntPtr.Zero;
        var sidHandle = GCHandle.Alloc(sidBytes, GCHandleType.Pinned);
        var inheritHandles = stackalloc IntPtr[3];
        inheritHandles[0] = stdinRead.DangerousGetHandle();
        inheritHandles[1] = stdoutWrite.DangerousGetHandle();
        inheritHandles[2] = stderrWrite.DangerousGetHandle();
        try
        {
            var capabilities = new Native.SECURITY_CAPABILITIES { AppContainerSid = sidHandle.AddrOfPinnedObject() };
            var childPolicy = Native.PROCESS_CREATION_CHILD_PROCESS_RESTRICTED;

            var size = IntPtr.Zero;
            Native.InitializeProcThreadAttributeList(IntPtr.Zero, 3, 0, ref size);
            attributeList = Marshal.AllocHGlobal(size);
            Check(Native.InitializeProcThreadAttributeList(attributeList, 3, 0, ref size), "InitializeProcThreadAttributeList");
            Check(Native.UpdateProcThreadAttribute(attributeList, 0, Native.PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES,
                (IntPtr)(&capabilities), (IntPtr)sizeof(Native.SECURITY_CAPABILITIES), IntPtr.Zero, IntPtr.Zero), "UpdateProcThreadAttribute(security)");
            Check(Native.UpdateProcThreadAttribute(attributeList, 0, Native.PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                (IntPtr)inheritHandles, (IntPtr)(sizeof(IntPtr) * 3), IntPtr.Zero, IntPtr.Zero), "UpdateProcThreadAttribute(handles)");
            Check(Native.UpdateProcThreadAttribute(attributeList, 0, Native.PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY,
                (IntPtr)(&childPolicy), (IntPtr)sizeof(uint), IntPtr.Zero, IntPtr.Zero), "UpdateProcThreadAttribute(child policy)");

            var startup = new Native.STARTUPINFOEX();
            startup.StartupInfo.cb = sizeof(Native.STARTUPINFOEX);
            startup.StartupInfo.dwFlags = Native.STARTF_USESTDHANDLES;
            startup.StartupInfo.hStdInput = stdinRead.DangerousGetHandle();
            startup.StartupInfo.hStdOutput = stdoutWrite.DangerousGetHandle();
            startup.StartupInfo.hStdError = stderrWrite.DangerousGetHandle();
            startup.lpAttributeList = attributeList;

            var commandLine = new StringBuilder(Quote(spec.Executable));
            foreach (var arg in spec.Arguments)
            {
                commandLine.Append(' ').Append(Quote(arg));
            }

            // The block is NUL-separated with a double NUL terminator; pass raw memory so nothing truncates it.
            var environment = Marshal.StringToHGlobalUni(BuildEnvironmentBlock(spec.Environment));
            // DETACHED_PROCESS (not CREATE_NO_WINDOW): no console means no conhost.exe child, which the
            // child-process restriction would otherwise block (DLL init failure 0xC0000142).
            const uint flags = Native.EXTENDED_STARTUPINFO_PRESENT | Native.CREATE_SUSPENDED | Native.DETACHED_PROCESS | Native.CREATE_UNICODE_ENVIRONMENT;
            var created = Native.CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environment, spec.WorkingDirectory, ref startup, out var pi);
            var createError = Marshal.GetLastPInvokeError();
            Marshal.FreeHGlobal(environment);
            if (!created)
            {
                Marshal.SetLastPInvokeError(createError);
                var error = Marshal.GetLastPInvokeError();
                throw new Win32Exception(error, $"Could not start sandboxed process '{spec.Executable}' (Win32 error {error}: {new Win32Exception(error).Message}).");
            }

            // Job Object before the first instruction runs (process was created suspended).
            job = CreateJob(spec.MemoryLimitBytes);
            if (!Native.AssignProcessToJobObject(job, pi.hProcess))
            {
                var error = Marshal.GetLastPInvokeError();
                Native.TerminateProcess(pi.hProcess, 1);
                Native.CloseHandle(pi.hThread);
                Native.CloseHandle(pi.hProcess);
                throw new Win32Exception(error, "Could not place the sandboxed process in its Job Object.");
            }

            Native.ResumeThread(pi.hThread);
            Native.CloseHandle(pi.hThread);

            var process = new SandboxedProcess(pi.hProcess, pi.dwProcessId, job, IsolationLevel.Sandboxed, stdinWrite, stdoutRead, stderrRead);
            job = IntPtr.Zero; // owned by the process wrapper now
            return process;
        }
        finally
        {
            // The child holds its own copies now.
            stdinRead.Dispose();
            stdoutWrite.Dispose();
            stderrWrite.Dispose();
            if (attributeList != IntPtr.Zero)
            {
                Native.DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
            }

            sidHandle.Free();
            if (job != IntPtr.Zero)
            {
                Native.CloseHandle(job);
            }
        }
    }

    private static unsafe IntPtr CreateJob(long memoryLimit)
    {
        var job = Native.CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateJobObject failed.");
        }

        var info = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags =
            Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | Native.JOB_OBJECT_LIMIT_ACTIVE_PROCESS |
            Native.JOB_OBJECT_LIMIT_PROCESS_MEMORY | Native.JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION;
        info.BasicLimitInformation.ActiveProcessLimit = 1;
        info.ProcessMemoryLimit = (UIntPtr)(ulong)memoryLimit;
        if (!Native.SetInformationJobObject(job, Native.JobObjectExtendedLimitInformation, (IntPtr)(&info), (uint)sizeof(Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
        {
            var error = Marshal.GetLastPInvokeError();
            Native.CloseHandle(job);
            throw new Win32Exception(error, "SetInformationJobObject failed.");
        }

        var ui = new Native.JOBOBJECT_BASIC_UI_RESTRICTIONS { UIRestrictionsClass = Native.JOB_OBJECT_UILIMIT_ALL };
        Native.SetInformationJobObject(job, Native.JobObjectBasicUIRestrictions, (IntPtr)(&ui), (uint)sizeof(Native.JOBOBJECT_BASIC_UI_RESTRICTIONS));
        return job;
    }

    /// <summary>Creates a pipe; returns (child end: inheritable, parent end: not inheritable).</summary>
    private static void CreatePipePair(out SafeFileHandle childEnd, out SafeFileHandle parentEnd, bool parentReads)
    {
        var sa = new Native.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<Native.SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
        if (!Native.CreatePipe(out var read, out var write, ref sa, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreatePipe failed.");
        }

        childEnd = parentReads ? write : read;
        parentEnd = parentReads ? read : write;
        Native.SetHandleInformation(parentEnd, Native.HANDLE_FLAG_INHERIT, 0);
    }

    private static string BuildEnvironmentBlock(IReadOnlyDictionary<string, string> extra)
    {
        // Minimal environment: nothing from the user's session leaks in (no tokens, no PATH secrets).
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // LOCALAPPDATA is required: CreateProcess fails with ERROR_ENVVAR_NOT_FOUND (203) for AppContainer
        // launches without it (Windows uses it to set up the container's own data folder).
        foreach (var key in new[] { "SystemRoot", "SystemDrive", "windir", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "OS", "LOCALAPPDATA" })
        {
            var value = System.Environment.GetEnvironmentVariable(key);
            if (value is not null)
            {
                env[key] = value;
            }
        }

        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_NOLOGO"] = "1";
        foreach (var (k, v) in extra)
        {
            env[k] = v;
        }

        var sb = new StringBuilder();
        foreach (var (k, v) in env)
        {
            sb.Append(k).Append('=').Append(v).Append('\0');
        }

        return sb.Append('\0').ToString();
    }

    private static string Quote(string arg) =>
        arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0 ? arg : "\"" + arg.Replace("\\\"", "\\\\\"").Replace("\"", "\\\"") + "\"";

    private static void Check(bool ok, string what)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), what + " failed.");
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class SandboxedProcess : ISandboxedProcess
{
    private readonly IntPtr _process;
    private IntPtr _job;
    private readonly Lazy<Task<int>> _exit;
    private int _disposed;

    public SandboxedProcess(IntPtr process, int pid, IntPtr job, IsolationLevel isolation, SafeFileHandle stdin, SafeFileHandle stdout, SafeFileHandle stderr)
    {
        _process = process;
        _job = job;
        ProcessId = pid;
        Isolation = isolation;
        StandardInput = new FileStream(stdin, FileAccess.Write, 1, isAsync: false);
        StandardOutput = new FileStream(stdout, FileAccess.Read, 1, isAsync: false);
        StandardError = new FileStream(stderr, FileAccess.Read, 1, isAsync: false);
        _exit = new Lazy<Task<int>>(() => Task.Run(() =>
        {
            Native.WaitForSingleObject(_process, Native.INFINITE);
            Native.GetExitCodeProcess(_process, out var code);
            return (int)code;
        }));
    }

    public int ProcessId { get; }

    public IsolationLevel Isolation { get; }

    public Stream StandardInput { get; }

    public Stream StandardOutput { get; }

    public Stream StandardError { get; }

    public bool HasExited => Native.WaitForSingleObject(_process, 0) == 0;

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) => _exit.Value.WaitAsync(cancellationToken);

    public void Kill()
    {
        if (_job != IntPtr.Zero)
        {
            Native.TerminateJobObject(_job, 137);
        }
        else
        {
            Native.TerminateProcess(_process, 137);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        StandardInput.Dispose();
        StandardOutput.Dispose();
        StandardError.Dispose();
        if (_job != IntPtr.Zero)
        {
            Native.CloseHandle(_job); // KILL_ON_JOB_CLOSE ends the process if still running
            _job = IntPtr.Zero;
        }

        if (_exit.IsValueCreated)
        {
            // Process is dead (job closed); let the waiter finish before releasing the handle.
            _exit.Value.Wait(TimeSpan.FromSeconds(5));
        }

        Native.CloseHandle(_process);
    }
}

[SupportedOSPlatform("windows")]
internal static class Native
{
    public const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    public const uint CREATE_SUSPENDED = 0x00000004;
    public const uint DETACHED_PROCESS = 0x00000008;
    public const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    public const int STARTF_USESTDHANDLES = 0x00000100;
    public const uint HANDLE_FLAG_INHERIT = 0x1;
    public const uint INFINITE = 0xFFFFFFFF;
    public static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002;
    public static readonly IntPtr PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES = 0x00020009;
    public static readonly IntPtr PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY = 0x0002000E;
    public const uint PROCESS_CREATION_CHILD_PROCESS_RESTRICTED = 0x01;
    public const int JobObjectBasicUIRestrictions = 4;
    public const int JobObjectExtendedLimitInformation = 9;
    public const uint JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x00000008;
    public const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x00000100;
    public const uint JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x00000400;
    public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    public const uint JOB_OBJECT_UILIMIT_ALL = 0x000000FF;

    [StructLayout(LayoutKind.Sequential)]
    public struct SECURITY_CAPABILITIES
    {
        public IntPtr AppContainerSid;
        public IntPtr Capabilities;
        public uint CapabilityCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_UI_RESTRICTIONS
    {
        public uint UIRestrictionsClass;
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    public static extern int CreateAppContainerProfile(string pszAppContainerName, string pszDisplayName, string pszDescription, IntPtr pCapabilities, uint dwCapabilityCount, out IntPtr ppSidAppContainerSid);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    public static extern int DeriveAppContainerSidFromAppContainerName(string pszAppContainerName, out IntPtr ppsidAppContainerSid);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    public static extern int DeleteAppContainerProfile(string pszAppContainerName);

    [DllImport("advapi32.dll")]
    public static extern IntPtr FreeSid(IntPtr pSid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetHandleInformation(SafeHandle hObject, uint dwMask, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetHandleInformation(IntPtr hObject, out uint lpdwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll")]
    public static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreateProcessW(string? lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);
}
