# Smoke the actual unpacked Release application on a disposable Windows CI runner.
# Never run against a developer's real account store.
param([Parameter(Mandatory=$true)][string]$Archive, [Parameter(Mandatory=$true)][string]$Evidence)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable GitHub-hosted CI runner required.' }
$data = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'FileFluss'
if (Test-Path $data) { throw 'Refusing to overwrite an existing FileFluss profile.' }
if (Get-Process FileFluss -ErrorAction SilentlyContinue) { throw 'FileFluss is already running.' }
$unpacked = Join-Path $env:RUNNER_TEMP ('ff-ui-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $Evidence | Out-Null
$Evidence = (Resolve-Path $Evidence).Path
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$process = $null
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SmokeWindow {
    [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(IntPtr className, string title);
    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);
    public static string DescribeWindows(uint pid) {
        var result = new System.Text.StringBuilder();
        EnumWindows(delegate(IntPtr hwnd, IntPtr param) {
            uint owner; GetWindowThreadProcessId(hwnd, out owner);
            if (owner == pid) { var title = new System.Text.StringBuilder(512); GetWindowText(hwnd,title,512); result.AppendLine(hwnd.ToString() + ": " + title.ToString()); }
            return true;
        },IntPtr.Zero);
        return result.ToString();
    }
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
'@
function Find-Named($root, [string]$name) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function Save-Window($element, [string]$name) {
    $rect = $element.Current.BoundingRectangle
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bounds = [System.Drawing.Rectangle]::Intersect($screen, [System.Drawing.Rectangle]::new([int]$rect.X, [int]$rect.Y, [int]$rect.Width, [int]$rect.Height))
    if ($bounds.Width -lt 100 -or $bounds.Height -lt 100) { throw 'No visible desktop window to capture.' }
    $bitmap = [System.Drawing.Bitmap]::new($bounds.Width,$bounds.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($bounds.Location,[System.Drawing.Point]::Empty,$bounds.Size)
        $bitmap.Save((Join-Path $Evidence $name),[System.Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}
try {
    Expand-Archive -LiteralPath $Archive -DestinationPath $unpacked
    $exe = Join-Path $unpacked 'FileFluss.exe'
    foreach ($required in @('FileFluss.exe','libnfs.dll','filefluss_nfs.dll','SMBLibrary.dll','ru\FileFluss.Core.resources.dll')) {
        if (-not (Test-Path (Join-Path $unpacked $required))) { throw "Archive missing $required" }
    }
    New-Item -ItemType Directory $data | Out-Null
    @{appLanguage='Russian';HasCompletedWelcome=$true;automaticUpdateChecksEnabled=$false;CacheAutoManage=$false} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $data 'settings.json')
    $process = Start-Process -FilePath $exe -WorkingDirectory $unpacked -PassThru
    $deadline = (Get-Date).AddSeconds(40)
    $main = $null
    do {
        Start-Sleep -Milliseconds 500
        $process.Refresh()
        if ($process.HasExited) { throw "FileFluss exited with $($process.ExitCode) before displaying its main window." }
        if ($process.MainWindowHandle -ne 0) {
            $main = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
        }
        if ($null -ne $main -and (Find-Named $main ('Поиск'))) { break }
    } while ((Get-Date) -lt $deadline)
    if ($null -eq $main) { throw 'No main window.' }
    foreach ($name in @('Поиск','Передачи','Синхронизация')) {
        if (-not (Find-Named $main $name)) { throw "Russian control missing: $name" }
    }
    $mainHwnd = [IntPtr]$main.Current.NativeWindowHandle
    # Storage details arrive asynchronously; validate the real WPF progress
    # control and localized caption, not only a view-model calculation.
    $capacityCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'SidebarCapacityBar')
    $deadline = (Get-Date).AddSeconds(30)
    $capacity = $null
    do {
        $capacity = $main.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $capacityCondition)
        if ($capacity -and -not $capacity.Current.IsOffscreen -and $capacity.Current.Name -and $capacity.Current.BoundingRectangle.Width -gt 20) { break }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    if (-not $capacity -or $capacity.Current.IsOffscreen -or -not $capacity.Current.Name -or $capacity.Current.BoundingRectangle.Width -le 20) { throw 'No visible sidebar storage capacity bar with a caption.' }
    $range = $capacity.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).Current
    if ($range.Minimum -ne 0 -or $range.Maximum -ne 1 -or $range.Value -lt 0 -or $range.Value -gt 1) { throw 'Invalid sidebar capacity range.' }
    Write-Host ('PASS: sidebar capacity bar: ' + $capacity.Current.Name + '; used=' + $range.Value)
    Save-Window $main 'main-ru.png'
    Write-Host 'PASS: unpacked application displays Russian main controls.'
    $add = Find-Named $main 'Добавить облачный аккаунт…'
    if (-not $add) { throw 'Add account button missing.' }
    $add.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $deadline = (Get-Date).AddSeconds(10)
    $dialog = $null
    # The UIA tree of the owner may include its modal descendants. Find the
    # actual top-level dialog by exact localized caption, then verify its HWND
    # and process, before checking its controls or sending WM_CLOSE.
    $dialogHwnd = [IntPtr]::Zero
    do {
        Start-Sleep -Milliseconds 300
        $candidate = [SmokeWindow]::FindWindow([IntPtr]::Zero, 'Добавить облачный аккаунт')
        if ($candidate -eq [IntPtr]::Zero -or $candidate -eq $mainHwnd) { continue }
        [uint32]$ownerPid = 0
        [void][SmokeWindow]::GetWindowThreadProcessId($candidate,[ref]$ownerPid)
        if ($ownerPid -ne $process.Id) { continue }
        $element = [System.Windows.Automation.AutomationElement]::FromHandle($candidate)
        if ($element -and (Find-Named $element 'Yandex Disk') -and (Find-Named $element 'SMB') -and (Find-Named $element 'NFS')) {
            $dialog = $element; $dialogHwnd = $candidate
        }
    } while ($null -eq $dialog -and (Get-Date) -lt $deadline)
    if (-not $dialog) {
        Write-Host ([SmokeWindow]::DescribeWindows([uint32]$process.Id))
        if ($candidate -ne [IntPtr]::Zero) {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($candidate)
            if ($window) {
                $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Set-Content (Join-Path $Evidence 'picker-control-names.txt')
            }
        }
        throw 'Account picker does not expose all three new providers.'
    }
    Save-Window $dialog 'account-picker.png'
    Write-Host 'PASS: account picker exposes Yandex Disk, SMB and NFS.'
    Write-Host "Main HWND: $mainHwnd; picker HWND: $dialogHwnd; PID: $($process.Id)"
    if ($dialogHwnd -eq $mainHwnd) { throw 'Dialog and main window must be distinct.' }
    if (-not [SmokeWindow]::PostMessage($dialogHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Could not post close to account picker.' }
    $deadline = (Get-Date).AddSeconds(10)
    while (([SmokeWindow]::IsWindow($dialogHwnd) -or -not [SmokeWindow]::IsWindowEnabled($mainHwnd)) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    if ([SmokeWindow]::IsWindow($dialogHwnd) -or -not [SmokeWindow]::IsWindowEnabled($mainHwnd)) { throw 'Modal picker did not close or main window stayed disabled.' }
    Write-Host 'PASS: account picker closed; main window enabled.'
    # The cached Process.MainWindowHandle can temporarily point at the modal dialog.
    # Post the ordinary window-close message to the exact main HWND found at launch.
    if (-not [SmokeWindow]::PostMessage($mainHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero)) { throw 'Main window cannot be closed.' }
    if (-not $process.WaitForExit(30000)) { throw 'FileFluss did not shut down.' }
    Write-Host "Application exited: $($process.ExitCode)"
    if ($process.ExitCode -ne 0) { throw "Unexpected exit code $($process.ExitCode)" }
    $log = Join-Path $data 'logs\errors.log'
    if (Test-Path $log) { Copy-Item $log (Join-Path $Evidence 'errors.log'); throw 'Application recorded startup/runtime errors.' }
    @{status='PASS';archive=(Get-FileHash $Archive -Algorithm SHA256).Hash;language='ru';sidebarCapacity=$true;providers=@('Yandex Disk','SMB','NFS');exitCode=0;commit=$env:GITHUB_SHA} | ConvertTo-Json | Set-Content (Join-Path $Evidence 'receipt.json')
} catch {
    $_ | Out-String | Set-Content (Join-Path $Evidence 'smoke-error.txt')
    Write-Host "SMOKE FAILED: $($_.Exception.Message)"
    throw
} finally {
    # Do not let a locked file in the cleanup mask the actual test error.
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        if (-not $process.WaitForExit(10000)) { Write-Warning 'Forced cleanup process did not exit.' }
    }
    foreach ($folder in @($data,$unpacked)) {
        for ($i=0; $i -lt 6 -and (Test-Path $folder); $i++) {
            try { Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction Stop }
            catch { Start-Sleep -Milliseconds 500 }
        }
        if (Test-Path $folder) { Write-Warning "Temporary folder remains on the disposable runner: $folder" }
    }
}
