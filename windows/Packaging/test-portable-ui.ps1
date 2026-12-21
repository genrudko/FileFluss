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
$themeKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
$themeChanged = $false
$previousTheme = $null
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
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int show);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] struct POINT {
        public int X, Y;
        public POINT(int x, int y) { X=x; Y=y; }
    }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT point);
    static void CheckPoint(int x, int y, uint pid) {
        uint owner; GetWindowThreadProcessId(WindowFromPoint(new POINT(x,y)),out owner);
        if(owner != pid) throw new InvalidOperationException("Drag point does not belong to isolated FileFluss process.");
    }
    public static void Drag(int sx,int sy,int dx,int dy,uint pid) {
        CheckPoint(sx,sy,pid); CheckPoint(dx,dy,pid);
        SetCursorPos(sx,sy); System.Threading.Thread.Sleep(120);
        mouse_event(2,0,0,0,UIntPtr.Zero);
        try {
            for(int i=1;i<=24;i++) {
                SetCursorPos(sx+(dx-sx)*i/24,sy+(dy-sy)*i/24);
                System.Threading.Thread.Sleep(35);
            }
            System.Threading.Thread.Sleep(220);
        } finally { mouse_event(4,0,0,0,UIntPtr.Zero); }
    }
}
'@
function Find-Named($root, [string]$name) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function Find-Id($root, [string]$id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function Drag-ToFavorite($source, $destination, [uint32]$ownerPid) {
    if (-not $source -or -not $destination -or $source.Current.IsOffscreen -or $destination.Current.IsOffscreen) {
        throw 'Folder drag source or favorite target not visible.'
    }
    $a = $source.Current.BoundingRectangle
    $b = $destination.Current.BoundingRectangle
    if ($a.Width -lt 8 -or $a.Height -lt 8 -or $b.Width -lt 8 -or $b.Height -lt 8) { throw 'Empty drag bounds.' }
    [SmokeWindow]::Drag([int]($a.X + [Math]::Min(48,$a.Width/2)),[int]($a.Y+$a.Height/2),
        [int]($b.X+$b.Width/2),[int]($b.Y+$b.Height/2),$ownerPid)
}
function Check-Color([int]$x,[int]$y,[int[]]$expected,[string]$label) {
    $bitmap = [System.Drawing.Bitmap]::new(1,1)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($x,$y,0,0,$bitmap.Size)
        $color=$bitmap.GetPixel(0,0)
        if ([Math]::Abs($color.R-$expected[0]) -gt 12 -or [Math]::Abs($color.G-$expected[1]) -gt 12 -or [Math]::Abs($color.B-$expected[2]) -gt 12) {
            throw "$label rendered unexpected color $($color.R),$($color.G),$($color.B); expected $($expected -join ',')."
        }
        Write-Host "PASS: $label actual RGB $($color.R),$($color.G),$($color.B)"
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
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
    # This script is restricted to a disposable GitHub runner. Exercise the
    # reported dark-theme bug, restoring this runner's original preference.
    if (-not (Test-Path $themeKey)) { New-Item -Path $themeKey -Force | Out-Null }
    $previousTheme = Get-ItemProperty -Path $themeKey -Name AppsUseLightTheme -ErrorAction SilentlyContinue
    Set-ItemProperty -Path $themeKey -Name AppsUseLightTheme -Value 0 -Type DWord
    $themeChanged = $true
    $fixture = Join-Path $data 'ui-fixture'
    foreach ($name in @('ff-pin-header','ff-pin-row','ff-pin-target')) {
        New-Item -ItemType Directory -Force (Join-Path $fixture $name) | Out-Null
        Set-Content -Path (Join-Path (Join-Path $fixture $name) 'marker.txt') -Value $name
    }
    $settings = @{
        appLanguage='Russian';HasCompletedWelcome=$true;automaticUpdateChecksEnabled=$false;CacheAutoManage=$false;
        PanelStartupMode='Specific';SpecificLeft=@{kind='local';path=$fixture};SpecificRight=@{kind='local';path=$fixture};SinglePaneMode=$true;
        'sidebarWidth.left'=260;
        'sidebarFavorites.left'=@(@{id=[Guid]::NewGuid().ToString();displayName='ff-pin-target';icon='folder';location=@{kind='local';path=(Join-Path $fixture 'ff-pin-target')}})
    }
    $settings | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 (Join-Path $data 'settings.json')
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
    [void][SmokeWindow]::ShowWindow($mainHwnd,3)
    [void][SmokeWindow]::SetForegroundWindow($mainHwnd)
    Start-Sleep -Milliseconds 500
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
    # Verify actual rendered pixels, not merely a visible UIA control.
    $bar = $capacity.Current.BoundingRectangle
    $fraction = $range.Value
    if ($bar.Width*$fraction -ge 5) {
        $fill = if ($fraction -ge .9) { @(255,120,133) } else { @(54,179,236) }
        Check-Color ([int]($bar.X+$bar.Width*$fraction/2)) ([int]($bar.Y+$bar.Height/2)) $fill 'dark capacity fill'
    }
    if ($bar.Width*(1-$fraction) -ge 5) {
        Check-Color ([int]($bar.X+$bar.Width*($fraction+(1-$fraction)/2))) ([int]($bar.Y+$bar.Height/2)) @(73,72,80) 'dark capacity track'
    }
    # Exercise the actual modal OLE/WPF drag path on a disposable directory.
    $deadline=(Get-Date).AddSeconds(20)
    do {
        $source = Find-Named $main 'ff-pin-header'
        if ($source -and -not $source.Current.IsOffscreen) { break }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    $favorites = Find-Id $main 'SidebarFavoritesList'
    $header = Find-Id $main 'SidebarFavoritesHeader'
    Drag-ToFavorite $source $header ([uint32]$process.Id)
    $deadline=(Get-Date).AddSeconds(10)
    do {
        $favorites = Find-Id $main 'SidebarFavoritesList'
        $pinned = if ($favorites) { Find-Named $favorites 'ff-pin-header' } else { $null }
        if ($pinned) { break }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    if (-not $pinned) { throw 'Folder drag to Favorites header did not pin the folder.' }
    Write-Host 'PASS: drag to Favorites header pinned a local folder.'
    $target = Find-Named $favorites 'ff-pin-target'
    $source = Find-Named $main 'ff-pin-row'
    Drag-ToFavorite $source $target ([uint32]$process.Id)
    $deadline=(Get-Date).AddSeconds(10)
    do {
        $favorites = Find-Id $main 'SidebarFavoritesList'
        $pinned = if ($favorites) { Find-Named $favorites 'ff-pin-row' } else { $null }
        if ($pinned) { break }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    if (-not $pinned) { throw 'Folder drag onto an existing favorite did not pin the folder.' }
    if (-not (Test-Path (Join-Path $fixture 'ff-pin-header\marker.txt')) -or
        -not (Test-Path (Join-Path $fixture 'ff-pin-row\marker.txt')) -or
        (Test-Path (Join-Path $fixture 'ff-pin-target\ff-pin-row'))) {
        throw 'Pin operation unexpectedly copied or moved directory contents.'
    }
    Write-Host 'PASS: drag onto a favorite row pinned the folder without copying or moving contents.'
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
    $persisted = Get-Content -Raw (Join-Path $data 'settings.json') | ConvertFrom-Json
    foreach ($name in @('ff-pin-header','ff-pin-row')) {
        $matches = @($persisted.'sidebarFavorites.left' | Where-Object { $_.displayName -eq $name -and $_.location.path -eq (Join-Path $fixture $name) })
        if ($matches.Count -ne 1) { throw "Favorite persistence incorrect for $name." }
    }
    Write-Host 'PASS: both dragged favorites persisted with the original directory paths.'
    $log = Join-Path $data 'logs\errors.log'
    if (Test-Path $log) { Copy-Item $log (Join-Path $Evidence 'errors.log'); throw 'Application recorded startup/runtime errors.' }
    @{status='PASS';archive=(Get-FileHash $Archive -Algorithm SHA256).Hash;language='ru';sidebarCapacity=$true;darkCapacityPixels=$true;favoritesDragDrop=$true;providers=@('Yandex Disk','SMB','NFS');exitCode=0;commit=$env:GITHUB_SHA} | ConvertTo-Json | Set-Content (Join-Path $Evidence 'receipt.json')
} catch {
    $_ | Out-String | Set-Content (Join-Path $Evidence 'smoke-error.txt')
    Write-Host "SMOKE FAILED: $($_.Exception.Message)"
    throw
} finally {
    if ($themeChanged) {
        if ($null -ne $previousTheme) {
            Set-ItemProperty -Path $themeKey -Name AppsUseLightTheme -Value $previousTheme.AppsUseLightTheme -Type DWord -ErrorAction SilentlyContinue
        } else {
            Remove-ItemProperty -Path $themeKey -Name AppsUseLightTheme -ErrorAction SilentlyContinue
        }
    }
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
