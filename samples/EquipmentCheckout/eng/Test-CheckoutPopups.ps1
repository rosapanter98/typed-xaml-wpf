[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDll,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('Popups', 'KeyboardFocus', 'Composition', 'WindowLifetime', 'Controls', 'FormEditing', 'GridFill', 'Workflow', 'Extended', 'Stress', 'Suite')][string]$Probe = 'Popups',
    [ValidateSet('grid', 'grid-live', 'swap', 'memory', 'mixed')][string[]]$StressCase = @('grid', 'swap', 'memory', 'mixed')
)

$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class CheckoutPopupDesktop
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, XCount, YCount, Fill, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedBytes, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode,
        int flags, int access, IntPtr attributes);

    [DllImport("user32.dll")]
    public static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcess(string application, StringBuilder command,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, int flags,
        IntPtr environment, string currentDirectory, ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetExitCodeProcess(IntPtr handle, out int code);

    [DllImport("kernel32.dll")]
    public static extern bool TerminateProcess(IntPtr handle, int code);

    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr handle);
}
'@

$dll = (Resolve-Path -LiteralPath $AppDll).Path
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
$timeoutMs = if ($Probe -in 'Stress', 'Extended', 'Suite') { 300000 } else { 45000 }
$directory = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
function Invoke-CheckoutDesktopProbe([string]$argument, [string]$logName) {
    $logPath = Join-Path $directory $logName
    $desktopName = 'WXSG.Checkout.' + [Guid]::NewGuid().ToString('N')
    $desktop = [CheckoutPopupDesktop]::CreateDesktop($desktopName, 0, 0, 0, 0x1ff, 0)
    if ($desktop -eq [IntPtr]::Zero) { throw [ComponentModel.Win32Exception]::new() }

    $process = [CheckoutPopupDesktop+ProcessInfo]::new()
    $log = $null
    $code = -1
    try {
        $log = [IO.File]::Open($logPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        $logHandle = $log.SafeFileHandle.DangerousGetHandle()
        if (![CheckoutPopupDesktop]::SetHandleInformation($logHandle, 1, 1)) {
            throw [ComponentModel.Win32Exception]::new()
        }

        $startup = [CheckoutPopupDesktop+StartupInfo]::new()
        $startup.Size = [Runtime.InteropServices.Marshal]::SizeOf($startup)
        $startup.Desktop = 'winsta0\' + $desktopName
        $startup.Flags = 0x100
        $startup.StdOutput = $logHandle
        $startup.StdError = $logHandle
        $command = [Text.StringBuilder]::new('"' + $dotnet + '" "' + $dll + '" ' + $argument)
        if (![CheckoutPopupDesktop]::CreateProcess($dotnet, $command, 0, 0, $true, 0x08000000, 0,
                (Split-Path -Parent $dll), [ref]$startup, [ref]$process)) {
            throw [ComponentModel.Win32Exception]::new()
        }
        if ([CheckoutPopupDesktop]::WaitForSingleObject($process.Process, $timeoutMs) -ne 0) {
            [CheckoutPopupDesktop]::TerminateProcess($process.Process, 1) | Out-Null
            [CheckoutPopupDesktop]::WaitForSingleObject($process.Process, 5000) | Out-Null
            throw "The private probe process did not finish. See $logPath"
        }
        if (![CheckoutPopupDesktop]::GetExitCodeProcess($process.Process, [ref]$code)) {
            throw [ComponentModel.Win32Exception]::new()
        }
    }
    finally {
        if ($process.Thread -ne [IntPtr]::Zero) { [CheckoutPopupDesktop]::CloseHandle($process.Thread) | Out-Null }
        if ($process.Process -ne [IntPtr]::Zero) { [CheckoutPopupDesktop]::CloseHandle($process.Process) | Out-Null }
        if ($log) { $log.Dispose() }
        [CheckoutPopupDesktop]::CloseDesktop($desktop) | Out-Null
    }
    Get-Content -LiteralPath $logPath
    if ($code -ne 0) { throw "The private probe process exited with $code. See $logPath" }
}

# Extended runs the shared Checkout workflow, including LoanWorkspace when enabled.
# Controls is a separate executable (ControlsSmoke.dll).
$probes = if ($Probe -eq 'Suite') {
    'Extended', 'KeyboardFocus', 'WindowLifetime', 'Composition', 'Popups', 'Stress'
} else {
    $Probe
}
$cases = switch ($probes) {
    'Extended' { @{ Argument = '--verify "' + (Join-Path $directory 'workflow') + '"'; Log = 'extended.log' } }
    'Stress' {
        foreach ($name in $StressCase) {
            @{ Argument = "--verify-stress $name"; Log = "stress-$name.log" }
        }
    }
    'Workflow' { @{ Argument = '--verify-workflow "' + (Join-Path $directory 'workflow') + '"'; Log = 'workflow-verify.log' } }
    'Controls' { @{ Argument = '--verify-controls'; Log = 'controls-verify.log' } }
    'FormEditing' { @{ Argument = '--measure-form-edits'; Log = 'form-editing.log' } }
    'GridFill' { @{ Argument = '--measure-grid-fill'; Log = 'grid-fill.log' } }
    'KeyboardFocus' { @{ Argument = '--verify-keyboard-focus'; Log = 'keyboard-focus-verify.log' } }
    'WindowLifetime' { @{ Argument = '--verify-window-lifetime'; Log = 'window-lifetime-verify.log' } }
    'Composition' {
        @{ Argument = '--verify-composition stock'; Log = 'composition-stock.log' }
        @{ Argument = '--verify-composition compiled'; Log = 'composition-compiled.log' }
        @{ Argument = '--verify-composition stock-delayed'; Log = 'composition-delay-stock.log' }
        @{ Argument = '--verify-composition compiled-delayed'; Log = 'composition-delay-compiled.log' }
    }
    default { @{ Argument = '--verify-popups'; Log = 'popup-verify.log' } }
}
$failures = [System.Collections.Generic.List[string]]::new()
foreach ($case in $cases) {
    try {
        Invoke-CheckoutDesktopProbe -Argument $case.Argument -LogName $case.Log
    }
    catch {
        $failures.Add($_.Exception.Message)
    }
}
if ($failures.Count) { throw ($failures -join [Environment]::NewLine) }
