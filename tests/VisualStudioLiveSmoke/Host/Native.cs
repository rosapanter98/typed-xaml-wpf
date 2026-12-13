using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

internal static class Native
{
    internal static ProcessInfo Start(string executable, string directory, string privateDesktop, bool inherit, uint flags, params string[] args)
    {
        static string Quote(string value)
        {
            if (value.Contains('"') || value.EndsWith('\\'))
                throw new ArgumentException("The private launch arguments must be simple absolute paths or switch values.");
            return value.Any(char.IsWhiteSpace) ? "\"" + value + "\"" : value;
        }
        var command = new StringBuilder(string.Join(" ", args.Prepend(executable).Select(Quote)));
        var start = new StartupInfo
        {
            Size = (uint)Marshal.SizeOf<StartupInfo>(),
            Desktop = @"winsta0\" + privateDesktop
        };
        Require(CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, inherit,
            flags, IntPtr.Zero, directory, ref start, out var process));
        return process;
    }

    // The process image is available on the owned handle before MainModule has been initialized.
    internal static string ProcessImagePath(IntPtr process)
    {
        var path = new StringBuilder(32768);
        var size = path.Capacity;
        Require(QueryFullProcessImageName(process, 0, path, ref size));
        return path.ToString();
    }

    internal static IReadOnlyList<string> WindowTitlesOnCurrentDesktop(uint processId)
    {
        var titles = new List<string>();
        EnumDesktopWindows(GetThreadDesktop(GetCurrentThreadId()), (window, _) =>
        {
            GetWindowThreadProcessId(window, out var ownerPid);
            if (ownerPid != processId) return true;
            var caption = new StringBuilder(500);
            if (GetWindowText(window, caption, caption.Capacity) != 0) titles.Add(caption.ToString());
            return true;
        }, IntPtr.Zero);
        return titles;
    }

    internal static string InputDesktopName()
    {
        var handle = OpenInputDesktop(0, false, 1);
        if (handle == IntPtr.Zero) return "[unavailable]";
        try { return HandleName(handle) ?? "[unavailable]"; }
        finally { CloseDesktop(handle); }
    }

    internal static string? HandleName(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        var buffer = new StringBuilder(260);
        return GetUserObjectInformation(handle, 2, buffer, buffer.Capacity * 2, out _) ? buffer.ToString() : null;
    }

    internal static void Require(bool ok)
    {
        if (!ok) throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct StartupInfo
    {
        internal uint Size;
        internal string? Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, XCount, YCount, Fill, Flags;
        internal ushort ShowWindow, ReservedSize;
        internal IntPtr ReservedBytes, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInfo
    {
        internal IntPtr Process, Thread;
        internal uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BasicJobLimits
    {
        internal long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        internal uint LimitFlags;
        internal nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        internal uint ActiveProcessLimit;
        internal nuint Affinity;
        internal uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IoCounters
    {
        internal ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        internal ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BasicJobAccounting
    {
        internal long TotalUserTime, TotalKernelTime, ThisPeriodUserTime, ThisPeriodKernelTime;
        internal uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ExtendedJobLimits
    {
        internal BasicJobLimits Basic;
        internal IoCounters Counters;
        internal nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr CreateDesktop(string desktop, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool CloseDesktop(IntPtr handle);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetThreadDesktop(uint threadId);
    private delegate bool WindowCallback(IntPtr window, IntPtr context);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr context);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder caption, int capacity);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder information, int length, out int needed);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint ResumeThread(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetExitCodeProcess(IntPtr handle, out uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool TerminateProcess(IntPtr handle, uint exitCode);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool SetInformationJobObject(IntPtr handle, int infoClass, ref ExtendedJobLimits information, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out BasicJobAccounting information,
        uint length, out uint returnedLength);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
        bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfo start, out ProcessInfo process);
    [DllImport("ole32.dll")] internal static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable? table);
    [DllImport("ole32.dll")] internal static extern int CreateBindCtx(int reserved, out IBindCtx? context);
}
