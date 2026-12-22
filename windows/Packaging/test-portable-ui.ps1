# Smoke the actual unpacked Release application on a disposable Windows CI runner.
# Never run against a developer's real account store.
param([Parameter(Mandatory=$true)][string]$Archive, [Parameter(Mandatory=$true)][string]$Evidence,[string]$ShellFixture)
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
$shellTestKeys=@()
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SmokeWindow {
    [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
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
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    public static bool OwnsForeground(uint pid) {
        uint owner; GetWindowThreadProcessId(GetForegroundWindow(),out owner); return owner == pid;
    }
    public static void MiddleClick(int x,int y,uint pid) {
        CheckPoint(x,y,pid); SetCursorPos(x,y);
        mouse_event(0x20,0,0,0,UIntPtr.Zero);
        try { System.Threading.Thread.Sleep(60); }
        finally { mouse_event(0x40,0,0,0,UIntPtr.Zero); }
    }
    public static void SideClick(int x,int y,uint pid,uint button) {
        if(button!=1&&button!=2)throw new ArgumentOutOfRangeException("button");
        CheckPoint(x,y,pid);SetCursorPos(x,y);
        mouse_event(0x80,0,0,button,UIntPtr.Zero);
        try { System.Threading.Thread.Sleep(60); }
        finally { mouse_event(0x100,0,0,button,UIntPtr.Zero); }
    }
    public static void RightClick(int x,int y,uint pid) {
        CheckPoint(x,y,pid);SetCursorPos(x,y);
        mouse_event(8,0,0,0,UIntPtr.Zero);
        try { System.Threading.Thread.Sleep(60); }
        finally { mouse_event(0x10,0,0,0,UIntPtr.Zero); }
    }
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(uint eventId,uint flags,IntPtr item1,IntPtr item2);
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
function Wait-Until([scriptblock]$condition,[string]$failure,[int]$seconds=12) {
    $deadline=(Get-Date).AddSeconds($seconds)
    do {
        try { if (& $condition) { return } } catch [System.Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw $failure
}
function Set-CommandMode($root,[string]$name) {
    $selector=Find-Id $root 'CommandModeSelector'
    if (-not $selector -or $selector.Current.IsOffscreen) {throw 'Command mode selector not visible.'}
    $selection=$selector.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
    if (@($selection.Current.GetSelection() | ForEach-Object {$_.Current.Name}) -contains $name) {return}
    $selector.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Wait-Until {
        $current=Find-Id $root 'CommandModeSelector'
        $choice=Find-Named $current $name
        if (-not $choice) {
            $condition=[System.Windows.Automation.AndCondition]::new(
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$root.Current.ProcessId),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::ListItem))
            $choice=[System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        }
        if ($choice -and -not $choice.Current.IsOffscreen) {$script:modeChoice=$choice;return $true}
        return $false
    } "Command mode option missing: $name" 10
    $script:modeChoice.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Wait-Until {
        $current=Find-Id $root 'CommandModeSelector'
        $current -and -not $current.Current.IsOffscreen -and
            (@($current.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection() | ForEach-Object {$_.Current.Name}) -contains $name)
    } "Command mode did not switch: $name" 10
    $current=Find-Id $root 'CommandModeSelector'
    $current.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
}
function Tab-Buttons($panel) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'NavigationTabSelect')
    # The tab strip is non-virtualized. Offscreen tabs still belong to its
    # ordered group; a narrow dual-pane layout may clip some of them.
    foreach ($item in $panel.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition)) {
        $item
    }
}
function Tab-Titles($panel) {
    return (@(Tab-Buttons $panel) | ForEach-Object {$_.Current.Name}) -join '|'
}
function Wait-Tabs($panel,[string]$titles) {
    try {
        Wait-Until { (Tab-Titles $panel) -eq $titles } "Tab order expected $titles."
    } catch {
        Write-Host ('Actual tab order: ' + (Tab-Titles $panel))
        foreach ($t in @(Tab-Buttons $panel)) { Write-Host ("Tab: {0}; offscreen={1}; bounds={2}" -f $t.Current.Name,$t.Current.IsOffscreen,$t.Current.BoundingRectangle) }
        throw
    }
}
function Select-Tab($panel,[int]$index) {
    $tabs=@(Tab-Buttons $panel)
    if ($index -lt 0 -or $index -ge $tabs.Count) { throw "Tab index $index missing." }
    $tabs[$index].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { -not @(Tab-Buttons $panel)[$index].Current.IsOffscreen } "Selected tab $index was not brought into view."
}
function Send-TabKey([string]$keys,[uint32]$ownerPid) {
    if (-not [SmokeWindow]::OwnsForeground($ownerPid)) { throw 'FileFluss does not own foreground for keyboard test.' }
    [System.Windows.Forms.SendKeys]::SendWait($keys)
    Start-Sleep -Milliseconds 150
}
function Visible-Row($panel,[string]$name,[string]$view='NavigationFileList') {
    $list=Find-Id $panel $view
    if (-not $list -or $list.Current.IsOffscreen) { return $false }
    $row=Find-Named $list $name
    return $row -and -not $row.Current.IsOffscreen
}
function Wait-Row($panel,[string]$name,[string]$view='NavigationFileList') {
    Wait-Until { Visible-Row $panel $name $view } "Expected visible $view row $name."
}
function Middle-Open($panel,[string]$folder,[uint32]$ownerPid) {
    Wait-Row $panel $folder
    $row=Find-Named (Find-Id $panel 'NavigationFileList') $folder
    $rect=$row.Current.BoundingRectangle
    [SmokeWindow]::MiddleClick([int]($rect.X+[Math]::Min(48,$rect.Width/2)),[int]($rect.Y+$rect.Height/2),$ownerPid)
}
function Toggle-Panes($root) {
    $button=Find-Id $root 'NavigationPaneMode'
    if (-not $button) { throw 'Pane mode control missing.' }
    $button.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 400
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
function Check-ColorPatch($element,[int[]]$expected,[string]$label) {
    $rect=$element.Current.BoundingRectangle
    $width=[int]$rect.Width; $height=[int]$rect.Height
    if($width -lt 12 -or $height -lt 8){throw "$label has empty bounds."}
    $bitmap=[System.Drawing.Bitmap]::new($width,$height)
    $graphics=[System.Drawing.Graphics]::FromImage($bitmap)
    try{
        $graphics.CopyFromScreen([int]$rect.X,[int]$rect.Y,0,0,$bitmap.Size)
        $matches=0;$samples=0
        for($y=3;$y -lt ($height-3);$y+=3){
            for($x=3;$x -lt ($width-3);$x+=3){
                $c=$bitmap.GetPixel($x,$y);$samples++
                if([Math]::Abs($c.R-$expected[0]) -le 12 -and [Math]::Abs($c.G-$expected[1]) -le 12 -and [Math]::Abs($c.B-$expected[2]) -le 12){$matches++}
            }
        }
        if($samples -eq 0 -or $matches/$samples -lt .12){throw "$label lacks the selected surface RGB $($expected -join ','): $matches/$samples samples."}
        Write-Host "PASS: $label selected surface RGB $($expected -join ','); $matches/$samples samples."
    }finally{$graphics.Dispose();$bitmap.Dispose()}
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
    $settings.UseRibbon = $false
    $settings.ShowFolderTree = $false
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
    # Exercise real tab controls, keyboard routing, middle click, independent
    # history/sort/view, OLE reorder, and both panel groups.
    $left=Find-Id $main 'LeftNavigationPanel'
    if (-not $left) { throw 'Left panel automation root missing.' }
    Wait-Tabs $left 'ui-fixture'
    $newButton=Find-Id $left 'NavigationTabNew'
    if (-not $newButton) { throw 'New tab button missing.' }
    $newButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Tabs $left 'ui-fixture|ui-fixture'
    $closeCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'NavigationTabClose')
    $closeButtons=$left.FindAll([System.Windows.Automation.TreeScope]::Descendants,$closeCondition)
    if ($closeButtons.Count -ne 2) { throw 'Expected two close buttons.' }
    $closeButtons[1].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Tabs $left 'ui-fixture'
    Write-Host 'PASS: new-tab plus and close buttons.'
    Select-Tab $left 0
    Send-TabKey '^t' ([uint32]$process.Id)
    Wait-Tabs $left 'ui-fixture|ui-fixture'
    Middle-Open $left 'ff-pin-row' ([uint32]$process.Id)
    Wait-Tabs $left 'ui-fixture|ui-fixture|ff-pin-row'
    Wait-Row $left 'marker.txt'
    Send-TabKey '%{UP}' ([uint32]$process.Id)
    Wait-Row $left 'ff-pin-target'
    Send-TabKey '%{LEFT}' ([uint32]$process.Id)
    Wait-Row $left 'marker.txt'
    $listRect=(Find-Id $left 'NavigationFileList').Current.BoundingRectangle
    [SmokeWindow]::SideClick([int]($listRect.X+$listRect.Width/2),[int]($listRect.Y+$listRect.Height/2),[uint32]$process.Id,2)
    Wait-Row $left 'ff-pin-target'
    $listRect=(Find-Id $left 'NavigationFileList').Current.BoundingRectangle
    [SmokeWindow]::SideClick([int]($listRect.X+$listRect.Width/2),[int]($listRect.Y+$listRect.Height/2),[uint32]$process.Id,1)
    Wait-Row $left 'marker.txt'
    Write-Host 'PASS: physical XButton2 forward and XButton1 back.'
    Send-TabKey '^2' ([uint32]$process.Id)
    Send-TabKey '^+2' ([uint32]$process.Id)
    Wait-Row $left 'marker.txt' 'NavigationFileGallery'
    Send-TabKey '^{TAB}' ([uint32]$process.Id)
    Wait-Row $left 'ff-pin-target'
    Send-TabKey '^+{TAB}' ([uint32]$process.Id)
    Wait-Row $left 'marker.txt' 'NavigationFileGallery'
    Write-Host 'PASS: new tabs, middle click, back/forward and independent gallery state.'
    $tabs=@(Tab-Buttons $left)
    if ($tabs[2].Current.IsOffscreen -or $tabs[0].Current.IsOffscreen) { throw 'Mouse reorder endpoints are not visible.' }
    $source=$tabs[2].Current.BoundingRectangle
    $target=$tabs[0].Current.BoundingRectangle
    [SmokeWindow]::Drag([int]($source.X+$source.Width/2),[int]($source.Y+$source.Height/2),
        [int]($target.X+8),[int]($target.Y+$target.Height/2),[uint32]$process.Id)
    Wait-Tabs $left 'ff-pin-row|ui-fixture|ui-fixture'
    Select-Tab $left 1
    Wait-Row $left 'ff-pin-target'
    Send-TabKey '^w' ([uint32]$process.Id)
    Wait-Tabs $left 'ff-pin-row|ui-fixture'
    Select-Tab $left 0
    Wait-Row $left 'marker.txt' 'NavigationFileGallery'
    Write-Host 'PASS: actual tab mouse reorder and Ctrl+W.'
    Toggle-Panes $main
    $right=Find-Id $main 'RightNavigationPanel'
    if (-not $right) { throw 'Right panel automation root missing.' }
    Wait-Tabs $right 'ui-fixture'
    Select-Tab $right 0
    Send-TabKey '^w' ([uint32]$process.Id)
    Wait-Tabs $right 'ui-fixture'
    Middle-Open $right 'ff-pin-target' ([uint32]$process.Id)
    Wait-Tabs $right 'ui-fixture|ff-pin-target'
    Wait-Row $right 'marker.txt'
    Wait-Tabs $left 'ff-pin-row|ui-fixture'
    Wait-Until { $right.Current.ItemStatus -eq 'Активная панель' -and $left.Current.ItemStatus -eq 'Неактивная панель' } 'Right pane active state missing.'
    $r=$right.Current.BoundingRectangle
    Check-Color ([int]($r.X+$r.Width/2)) ([int]($r.Y+1)) @(54,179,236) 'right pane actual active line'
    $selectedTab=@(Tab-Buttons $right)[1]
    Wait-Until { $selectedTab.Current.ItemStatus -eq 'Выбранная вкладка' } 'Selected right tab state missing.'
    $otherTab=@(Tab-Buttons $left)[0]
    Wait-Until { $otherTab.Current.ItemStatus -eq 'Выбранная вкладка' } 'Inactive pane selected tab state missing.'
    Check-ColorPatch $selectedTab @(32,82,117) 'dark active selected tab'
    Check-ColorPatch $otherTab @(54,69,85) 'dark inactive selected tab'
    $selectedRow=Find-Named (Find-Id $right 'NavigationFileList') 'marker.txt'
    $selectedRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 250
    Check-ColorPatch $selectedRow @(32,82,117) 'dark active selected file'
    Save-Window $main 'tabs-dual.png'
    Select-Tab $left 0
    Wait-Until { $left.Current.ItemStatus -eq 'Активная панель' -and $right.Current.ItemStatus -eq 'Неактивная панель' } 'Left pane active state missing.'
    $r=$left.Current.BoundingRectangle
    Check-Color ([int]($r.X+$r.Width/2)) ([int]($r.Y+1)) @(54,179,236) 'left pane actual active line'
    Check-ColorPatch $selectedRow @(54,69,85) 'dark inactive selected file'
    Check-ColorPatch (@(Tab-Buttons $left)[0]) @(32,82,117) 'dark switched selected tab'
    Save-Window $main 'active-left-dark-ru.png'
    Wait-Row $left 'marker.txt' 'NavigationFileGallery'
    Toggle-Panes $main
    Wait-Tabs $left 'ff-pin-row|ui-fixture'
    Save-Window $main 'main-ru.png'
    Write-Host 'PASS: independent left/right tab groups and single-pane mode.'
    Write-Host 'PASS: unpacked application displays Russian main controls.'
    if($ShellFixture){
        $ShellFixture=(Resolve-Path $ShellFixture).Path
        $suffix=[Guid]::NewGuid().ToString('N')
        $ext='.ffsmoke'+$suffix
        $progid='FileFluss.Smoke.'+$suffix
        $extKey='HKCU:\Software\Classes\'+$ext
        $classKey='HKCU:\Software\Classes\'+$progid
        # Use the documented named SubCommands store, with two entries. A
        # one-entry ExtendedSubCommandsKey was exposed by this Shell as a leaf.
        $verb1='FileFluss.Smoke.'+$suffix+'.One'
        $verb2='FileFluss.Smoke.'+$suffix+'.Two'
        $verb3='FileFluss.Smoke.'+$suffix+'.Three'
        $store='HKLM:\Software\Microsoft\Windows\CurrentVersion\Explorer\CommandStore\shell\'
        $command1=$store+$verb1; $command2=$store+$verb2; $command3=$store+$verb3
        $shellTestKeys=@($extKey,$classKey,$command1,$command2,$command3)
        New-Item $extKey -Force | Out-Null
        Set-Item $extKey $progid
        $cascade=$classKey+'\shell\FFSmokeCascade'
        New-Item $cascade -Force | Out-Null
        New-ItemProperty $cascade -Name MUIVerb -Value 'FileFluss shell test tools' -PropertyType String -Force | Out-Null
        New-ItemProperty $cascade -Name SubCommands -Value ($verb1+';'+$verb2) -PropertyType String -Force | Out-Null
        $duplicate=$classKey+'\shell\FFSmokeCascadeDuplicate'
        New-Item $duplicate -Force | Out-Null
        New-ItemProperty $duplicate -Name MUIVerb -Value 'FileFluss shell test tools' -PropertyType String -Force | Out-Null
        New-ItemProperty $duplicate -Name SubCommands -Value ($verb1+';'+$verb3) -PropertyType String -Force | Out-Null
        foreach($command in @($command1,$command2,$command3)){
            New-Item ($command+'\command') -Force | Out-Null
            $label=if($command -eq $command1){'FileFluss shell test selection'}elseif($command -eq $command2){'FileFluss shell test alternate'}else{'FileFluss shell test unique'}
            Set-Item $command $label
            Set-Item ($command+'\command') ('"'+$ShellFixture+'" --shell-probe "%1"')
        }
        [SmokeWindow]::SHChangeNotify(0x08000000,0,[IntPtr]::Zero,[IntPtr]::Zero)
        $file=Join-Path $fixture ('selection'+$ext)
        Set-Content -LiteralPath $file 'shell integration fixture'
        Select-Tab $left 1
        (Find-Id $main 'QuickCommandRefreshAll').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Row $left ([IO.Path]::GetFileName($file))
        $row=Find-Named (Find-Id $left 'NavigationFileList') ([IO.Path]::GetFileName($file))
        $row.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView()
        $rect=$row.Current.BoundingRectangle
        [SmokeWindow]::RightClick([int]($rect.X+[Math]::Min(50,$rect.Width/2)),[int]($rect.Y+$rect.Height/2),[uint32]$process.Id)
        # A WPF Popup may expose the same visible MenuItem through both its
        # owner and popup automation providers. Count distinct on-screen rows,
        # not aliases in the desktop UIA tree. Keep the exact command element.
        function Find-VisibleShellRows([string]$caption,[int]$ownerPid){
            $match=[System.Windows.Automation.AndCondition]::new(
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$caption),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$ownerPid),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::MenuItem))
            $positions=@{}
            foreach($item in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants,$match)){
                if($item.Current.IsOffscreen){continue}
                $bounds=$item.Current.BoundingRectangle
                if($bounds.Width -le 0 -or $bounds.Height -le 0){continue}
                $key='{0},{1},{2},{3}' -f [Math]::Round($bounds.X),[Math]::Round($bounds.Y),[Math]::Round($bounds.Width),[Math]::Round($bounds.Height)
                if(-not $positions.ContainsKey($key)){$positions[$key]=$item}
            }
            foreach($item in $positions.Values){$item}
        }
        Wait-Until {
            $visibleCascades=@(Find-VisibleShellRows 'FileFluss shell test tools' $process.Id)
            if($visibleCascades.Count -ne 1){return $false}
            $script:shellCascade=$visibleCascades[0];return $true
        } 'Registered Shell cascade is not visible exactly once in FileFluss.' 20
        $shellCascade.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $expectedLeaves=@('FileFluss shell test selection','FileFluss shell test alternate','FileFluss shell test unique')
        Wait-Until {
            foreach($leafCaption in $expectedLeaves){
                $visibleLeaves=@(Find-VisibleShellRows $leafCaption $process.Id)
                if($visibleLeaves.Count -ne 1){return $false}
                if($leafCaption -eq $expectedLeaves[0]){$script:shellLeaf=$visibleLeaves[0]}
            }
            return $true
        } 'Merged Shell submenu must contain each of the three expected commands exactly once.' 20
        Save-Window $main 'merged-shell-cascade.png'
        $shellLeaf.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $receipt=$file+'.shell-receipt.json'
        Wait-Until {Test-Path -LiteralPath $receipt} 'Actual Shell command did not receive selection.' 20
        if((Get-Content -Raw -LiteralPath $receipt | ConvertFrom-Json).Selected -ne $file){throw 'Shell command received another selection.'}
        Remove-Item -LiteralPath $file,$receipt -Force
        foreach($key in $shellTestKeys){Remove-Item $key -Recurse -Force}
        $shellTestKeys=@()
        [SmokeWindow]::SHChangeNotify(0x08000000,0,[IntPtr]::Zero,[IntPtr]::Zero)
        Select-Tab $left 0
        Write-Host 'PASS: merged genuine registered Shell cascades preserve unique commands and invoke exact selected file.'
    }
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
    $leftSaved=$persisted.LeftTabs
    $rightSaved=$persisted.RightTabs
    if ($leftSaved.Tabs.Count -ne 2 -or $leftSaved.ActiveIndex -ne 0 -or
        $rightSaved.Tabs.Count -ne 2 -or $rightSaved.ActiveIndex -ne 1) { throw 'Tab groups or active indexes not persisted.' }
    $rowPath=Join-Path $fixture 'ff-pin-row'
    if ($leftSaved.Tabs[0].Location.path -ne $rowPath -or
        $leftSaved.Tabs[1].Location.path -ne $fixture -or
        $leftSaved.Tabs[0].ViewMode -ne 'Gallery' -or
        $leftSaved.Tabs[1].ViewMode -ne 'List' -or
        $leftSaved.Tabs[0].SortField -ne 'Date' -or
        $leftSaved.Tabs[0].SortAscending -ne $false -or
        $leftSaved.Tabs[0].History[$leftSaved.Tabs[0].HistoryIndex].path -ne $rowPath -or
        $leftSaved.Tabs[0].History[1].path -ne $fixture -or
        $rightSaved.Tabs[1].Location.path -ne (Join-Path $fixture 'ff-pin-target')) {
        throw 'Independent tab navigation/view/sort/history data not persisted.'
    }
    Write-Host 'PASS: exact tab order, active indexes, independent history and view options persisted.'
    # Relaunch the SAME extracted EXE and settings to verify actual restoration.
    $process=Start-Process -FilePath $exe -WorkingDirectory $unpacked -PassThru
    $main=$null
    Wait-Until {
        $process.Refresh()
        if ($process.HasExited) { throw "Restored app exited: $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne 0) {
            $script:restoredMain=[System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            return $null -ne (Find-Id $script:restoredMain 'LeftNavigationPanel')
        }
        return $false
    } 'Restored main window missing.' 40
    $main=$script:restoredMain
    $mainHwnd=[IntPtr]$main.Current.NativeWindowHandle
    [void][SmokeWindow]::ShowWindow($mainHwnd,3)
    [void][SmokeWindow]::SetForegroundWindow($mainHwnd)
    $left=Find-Id $main 'LeftNavigationPanel'
    Wait-Tabs $left 'ff-pin-row|ui-fixture'
    Wait-Row $left 'marker.txt' 'NavigationFileGallery'
    Select-Tab $left 0
    Send-TabKey '%{RIGHT}' ([uint32]$process.Id)
    Wait-Row $left 'ff-pin-target' 'NavigationFileGallery'
    Send-TabKey '%{LEFT}' ([uint32]$process.Id)
    Wait-Row $left 'marker.txt' 'NavigationFileGallery'
    Toggle-Panes $main
    $right=Find-Id $main 'RightNavigationPanel'
    Wait-Tabs $right 'ui-fixture|ff-pin-target'
    Wait-Row $right 'marker.txt'
    Save-Window $main 'tabs-restored.png'
    if (-not [SmokeWindow]::PostMessage($mainHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero) -or
        -not $process.WaitForExit(30000) -or $process.ExitCode -ne 0) { throw 'Restored application did not exit cleanly.' }
    Write-Host 'PASS: both tab groups restored after restart, including history and gallery.'
    # A separate launch verifies the new ribbon without weakening the legacy regression.
    Set-Content -Path (Join-Path $fixture 'ff-modern-file.txt') -Value 'ff-modern-preview-sentinel'
    $large=Join-Path $fixture 'ff-modern-speed.bin'
    $stream=[IO.File]::Open($large,[IO.FileMode]::CreateNew)
    try { $stream.SetLength(8MB) } finally { $stream.Dispose() }
    $modernDestination=Join-Path $data 'modern-transfer-destination'
    New-Item -ItemType Directory -Force $modernDestination | Out-Null
    Set-ItemProperty -Path $themeKey -Name AppsUseLightTheme -Value 1
    $persisted=Get-Content -Raw (Join-Path $data 'settings.json') | ConvertFrom-Json
    $persisted.SinglePaneMode=$true
    $persisted.UseRibbon=$true
    $persisted.RibbonCollapsed=$false
    $persisted.ShowFolderTree=$false
    $persisted.ShowTreeCapacity=$false
    $persisted.PSObject.Properties.Remove('TreeCapacityPreferenceVersion')
    $persisted | ConvertTo-Json -Depth 20 | Set-Content -Encoding UTF8 (Join-Path $data 'settings.json')
    $process=Start-Process -FilePath $exe -WorkingDirectory $unpacked -PassThru
    $main=$null
    Wait-Until {
        $process.Refresh()
        if ($process.HasExited) { throw "Ribbon app exited: $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne 0) {
            $script:ribbonMain=[System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            return $null -ne (Find-Id $script:ribbonMain 'RibbonTabView')
        }
        return $false
    } 'Ribbon controls not found.' 40
    $main=$script:ribbonMain
    $mainHwnd=[IntPtr]$main.Current.NativeWindowHandle
    [void][SmokeWindow]::ShowWindow($mainHwnd,3)
    [void][SmokeWindow]::SetForegroundWindow($mainHwnd)
    $dpi=[SmokeWindow]::GetDpiForWindow($mainHwnd)
    if($dpi -lt 96){throw 'Invalid window DPI.'}
    $heights=@{}
    foreach($id in @('RibbonTabHome','RibbonTabView','RibbonMainMenu','RibbonQuickAccessHeader','CommandModeSelector')){
        $control=Find-Id $main $id
        if(-not $control -or $control.Current.IsOffscreen){throw "Compact header control missing: $id"}
        $dip=$control.Current.BoundingRectangle.Height*96/$dpi
        if($dip -lt 22 -or $dip -gt 30){throw "Unexpected header height: $id = $dip DIP"}
        $heights[$id]=$dip
    }
    @{dpi=$dpi;heightsDip=$heights} | ConvertTo-Json | Set-Content (Join-Path $Evidence 'header-measurements.json')
    Save-Window $main 'compact-ribbon-header.png'
    Write-Host 'PASS compact 28 DIP ribbon header controls.'
    $viewTab=Find-Id $main 'RibbonTabView'
    $viewTab.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $null -ne (Find-Id $main 'RibbonChooseColumns') } 'View ribbon commands missing.'
    Save-Window $main 'ribbon-view-ru.png'
    Set-CommandMode $main 'Свёрнутая лента'
    Wait-Until { $null -eq (Find-Id $main 'RibbonChooseColumns') } 'Ribbon did not collapse.'
    Save-Window $main 'ribbon-collapsed-ru.png'
    Set-CommandMode $main 'Развёрнутая лента'
    Wait-Until { $null -ne (Find-Id $main 'RibbonChooseColumns') } 'Ribbon did not expand.'
    Set-CommandMode $main 'Компактная панель'
    Wait-Until { $null -eq (Find-Id $main 'RibbonTabView') } 'Compact mode did not hide ribbon.'
    Save-Window $main 'ribbon-compact-ru.png'
    Set-CommandMode $main 'Развёрнутая лента'
    Wait-Until { $null -ne (Find-Id $main 'RibbonChooseColumns') } 'Could not restore ribbon from compact mode.'
    Write-Host 'PASS: all three command modes can be selected and reversed using the same visible control.'
    (Find-Id $main 'RibbonChooseColumns').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $dialogHwnd=[IntPtr]::Zero
    Wait-Until {
        $candidate=[SmokeWindow]::FindWindow([IntPtr]::Zero,'Выбрать столбцы…')
        if ($candidate -eq [IntPtr]::Zero -or $candidate -eq $mainHwnd) {return $false}
        $ownerPid=[uint32]0
        [void][SmokeWindow]::GetWindowThreadProcessId($candidate,[ref]$ownerPid)
        if ($ownerPid -ne [uint32]$process.Id) {return $false}
        $script:columnDialog=[System.Windows.Automation.AutomationElement]::FromHandle($candidate)
        $script:columnDialogHwnd=$candidate
        return $null -ne (Find-Id $script:columnDialog 'FileColumnChooserGrid')
    } 'Actual column chooser did not open.' 20
    Save-Window $script:columnDialog 'column-chooser-ru.png'
    if (-not [SmokeWindow]::PostMessage($script:columnDialogHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero)) {throw 'Column chooser cannot close.'}
    Wait-Until { [SmokeWindow]::IsWindowEnabled($mainHwnd) -and -not [SmokeWindow]::IsWindow($script:columnDialogHwnd) } 'Column chooser did not close.'

    # Exercise the actual prepared transfer, search, preview and folder tree on a disposable fixture.
    function Open-ModernDialog([string]$title,[string]$id) {
        $script:modernDialog=$null
        Wait-Until {
            $candidate=[SmokeWindow]::FindWindow([IntPtr]::Zero,$title)
            if ($candidate -eq [IntPtr]::Zero -or $candidate -eq $mainHwnd) {return $false}
            $ownerPid=[uint32]0
            [void][SmokeWindow]::GetWindowThreadProcessId($candidate,[ref]$ownerPid)
            if ($ownerPid -ne [uint32]$process.Id) {return $false}
            $script:modernDialog=[System.Windows.Automation.AutomationElement]::FromHandle($candidate)
            return $null -ne (Find-Id $script:modernDialog $id)
        } "Modern dialog did not open: $title" 25
        return $script:modernDialog
    }
    function Close-ModernDialog($dialog) {
        $handle=[IntPtr]$dialog.Current.NativeWindowHandle
        if (-not [SmokeWindow]::PostMessage($handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero)) {throw 'Cannot close modern dialog.'}
        Wait-Until { -not [SmokeWindow]::IsWindow($handle) } 'Modern dialog did not close.'
    }
    function Invoke-Modern($root,[string]$id) {
        $control=Find-Id $root $id
        if (-not $control) {throw "Missing automation control: $id"}
        $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
    function Set-ModernText($root,[string]$id,[string]$value) {
        $control=Find-Id $root $id
        if (-not $control) {throw "Missing automation text field: $id"}
        $control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
    }
    $left=Find-Id $main 'LeftNavigationPanel'
    Select-Tab $left 1
    Wait-Row $left 'ff-modern-file.txt'
    $selectedTab=@(Tab-Buttons $left)[1]
    Wait-Until { $selectedTab.Current.ItemStatus -eq 'Выбранная вкладка' } 'Light selected tab state missing.'
    Check-ColorPatch $selectedTab @(191,226,249) 'light selected tab'
    $selectedRow=Find-Named (Find-Id $left 'NavigationFileList') 'ff-modern-file.txt'
    $selectedRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 250
    Check-ColorPatch $selectedRow @(191,226,249) 'light selected file'
    Save-Window $main 'selection-light-ru.png'
    # RC5: explicit recursive folder search and editable address, not global fan-out.
    $nested=Join-Path $fixture 'ff-inline-nested'
    New-Item -ItemType Directory -Force $nested | Out-Null
    Set-Content (Join-Path $nested 'ff-inline-only-hit.txt') 'nested match'
    Set-Content (Join-Path $modernDestination 'ff-inline-only-outside.txt') 'outside scope'
    Set-ModernText $main 'FolderSearchText' 'ff-inline-only'
    Invoke-Modern $main 'FolderSearchStart'
    Wait-Until {
        $grid=Find-Id $left 'FolderSearchGrid'
        $grid -and (Find-Named $grid 'ff-inline-only-hit.txt')
    } 'Inline search did not return nested fixture.' 30
    $grid=Find-Id $left 'FolderSearchGrid'
    if(Find-Named $grid 'ff-inline-only-outside.txt'){throw 'Inline search escaped the current folder.'}
    if(Visible-Row $left 'ff-modern-file.txt'){throw 'Underlying file list remained active during search.'}
    Save-Window $main 'inline-search-ru.png'
    Invoke-Modern $left 'FolderSearchClose'
    Wait-Row $left 'ff-modern-file.txt'
    Invoke-Modern $main 'GlobalAddressEdit'
    Wait-Until { $editor=Find-Id $main 'GlobalAddressEditor';$editor -and -not $editor.Current.IsOffscreen } 'Global editable address not visible.'
    $editor=Find-Id $main 'GlobalAddressEditor'
    $editor.SetFocus()
    Set-ModernText $main 'GlobalAddressEditor' $nested
    Send-TabKey '{ENTER}' ([uint32]$process.Id)
    Wait-Row $left 'ff-inline-only-hit.txt'
    Invoke-Modern $main 'GlobalAddressEdit'
    Wait-Until { $editor=Find-Id $main 'GlobalAddressEditor';$editor -and -not $editor.Current.IsOffscreen } 'Global editable address did not reopen.'
    (Find-Id $main 'GlobalAddressEditor').SetFocus()
    Set-ModernText $main 'GlobalAddressEditor' $fixture
    Send-TabKey '{ENTER}' ([uint32]$process.Id)
    Wait-Row $left 'ff-modern-file.txt'
    Remove-Item -LiteralPath $nested -Recurse -Force
    Remove-Item -LiteralPath (Join-Path $modernDestination 'ff-inline-only-outside.txt') -Force
    Write-Host 'PASS: inline scoped recursive search, read-only result presentation and global typed address.'

    Invoke-Modern $main 'QuickToolbarEdit'
    $custom=Open-ModernDialog 'Настроить быструю панель' 'QuickToolbarAvailable'
    $available=Find-Id $custom 'QuickToolbarAvailable'
    $newFolder=Find-Named $available 'Новая папка'
    if(-not $newFolder){throw 'New Folder command absent from quick toolbar catalog.'}
    $newFolder.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView()
    $newFolder.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-Modern $custom 'QuickToolbarAdd'
    Wait-Until { Find-Named (Find-Id $custom 'QuickToolbarSelected') 'Новая папка' } 'Quick toolbar Add did not update selection.'
    for($i=0;$i -lt 6;$i++){Invoke-Modern $custom 'QuickToolbarUp';Start-Sleep -Milliseconds 80}
    Save-Window $custom 'quick-toolbar-editor-ru.png'
    Invoke-Modern $custom 'QuickToolbarSave'
    Wait-Until { $button=Find-Id $main 'QuickCommandNewFolder';$button -and -not $button.Current.IsOffscreen } 'Saved quick command did not become visible.'
    $button=Find-Id $main 'QuickCommandNewFolder'
    $pathButton=Find-Id $main 'GlobalAddressEdit'
    $searchBox=Find-Id $main 'FolderSearchText'
    if($button.Current.BoundingRectangle.X -le $searchBox.Current.BoundingRectangle.Right -or
       $searchBox.Current.BoundingRectangle.X -le $pathButton.Current.BoundingRectangle.Right - 2){throw 'Quick toolbar overlaps path or search.'}
    Save-Window $main 'navigation-row-ru.png'
    Write-Host 'PASS: quick command add/reorder, save, right alignment and address/search separation.'
    $row=Find-Named (Find-Id $left 'NavigationFileList') 'ff-modern-file.txt'
    $row.SetFocus()
    $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-Modern $main 'RibbonPreviewPane'
    Wait-Until {
        $preview=Find-Id $main 'EmbeddedTextPreview'
        $preview -and $preview.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value.Contains('ff-modern-preview-sentinel')
    } 'Embedded preview did not display fixture bytes.' 20
    Save-Window $main 'embedded-preview-ru.png'
    Invoke-Modern $main 'RibbonPreviewPane'
    $beforeTreeTabs=Tab-Titles $left
    Invoke-Modern $main 'RibbonFolderTree'
    Wait-Until { $tree=Find-Id $main 'SidebarFolderTree';$tree -and -not $tree.Current.IsOffscreen } 'Folder tree did not appear.'
    foreach($id in @('SidebarDriveList','SidebarAccountList')){
        $old=Find-Id $main $id
        if($old -and -not $old.Current.IsOffscreen){throw "Duplicate flat navigation visible: $id"}
    }
    $tree=Find-Id $main 'SidebarFolderTree'
    $group=Find-Id $tree 'SidebarGroupdrives'
    if(-not $group){throw 'Unified local drive group missing.'}
    $group.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $rootCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'SidebarResourceRoot')
    Wait-Until { $tree.FindAll([System.Windows.Automation.TreeScope]::Descendants,$rootCondition).Count -gt 0 } 'No local roots appeared.' 20
    $roots=@($tree.FindAll([System.Windows.Automation.TreeScope]::Descendants,$rootCondition))
    if(@($roots | ForEach-Object {$_.Current.Name} | Select-Object -Unique).Count -ne $roots.Count){throw 'Duplicated root names in unified tree.'}
    $driveLetter=[IO.Path]::GetPathRoot($fixture).TrimEnd('\')
    $drive=@($roots | Where-Object {$_.Current.Name.Contains($driveLetter)}) | Select-Object -First 1
    if(-not $drive){throw "Fixture drive root not found: $driveLetter"}
    $drive.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $firstFolder=$fixture.Substring(3).Split('\')[0]
    Wait-Until {Find-Named $drive $firstFolder} 'Lazy drive expansion did not list the actual directory.' 25
    $drive.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Start-Sleep -Milliseconds 400
    if((Tab-Titles $left) -ne $beforeTreeTabs -or -not (Visible-Row $left 'ff-modern-file.txt')){throw 'Tree expansion/collapse navigated the active tab.'}
    Write-Host 'PASS: tree expansion and collapse preserve the active tab and file listing.'
    # A deliberately focused row can still be activated using Enter.
    $drive.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $drive.SetFocus()
    Send-TabKey '{ENTER}' ([uint32]$process.Id)
    Wait-Until { (Tab-Titles $left) -ne $beforeTreeTabs } 'Tree row activation did not navigate.'
    $back=Find-Id $main 'BackButton'
    if(-not $back){throw 'Back button missing.'}
    $back.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Tabs $left $beforeTreeTabs
    Wait-Row $left 'ff-modern-file.txt'
    Wait-Until { $bar=Find-Id $tree 'SidebarTreeCapacityBar';$bar -and -not $bar.Current.IsOffscreen } 'RC3 capacity default was not migrated.' 15
    $caption=Find-Id $tree 'SidebarTreeCapacityText'
    if(-not $caption -or $caption.Current.IsOffscreen){throw 'Capacity text missing from unified tree.'}
    Save-Window $main 'folder-tree-ru.png'
    Invoke-Modern $main 'RibbonStorageCapacity'
    Wait-Until { $bar=Find-Id $tree 'SidebarTreeCapacityBar';-not $bar -or $bar.Current.IsOffscreen } 'Capacity stayed visible after being disabled.' 15
    Save-Window $main 'folder-tree-capacity-off-ru.png'
    Invoke-Modern $main 'RibbonStorageCapacity'
    Wait-Until { $bar=Find-Id $tree 'SidebarTreeCapacityBar';$bar -and -not $bar.Current.IsOffscreen } 'Capacity toggle did not restore bars.' 15
    Write-Host 'PASS: unified resource tree migrated capacity on by default and supports off/on.'
    Invoke-Modern $main 'RibbonFolderTree'
    Wait-Tabs $left $beforeTreeTabs
    Wait-Row $left 'ff-modern-file.txt'
    Invoke-Modern $main 'RibbonTabTools'
    Invoke-Modern $main 'RibbonAdvancedSearch'
    $search=Open-ModernDialog 'Расширенный поиск' 'AdvancedSearchName'
    Set-ModernText $search 'AdvancedSearchName' 'ff-modern-file.txt'
    Invoke-Modern $search 'AdvancedSearchStart'
    Wait-Until {
        $grid=Find-Id $search 'AdvancedSearchResults'
        $grid -and (Find-Named $grid 'ff-modern-file.txt')
    } 'Advanced search did not return fixture.' 30
    Save-Window $search 'advanced-search-ru.png'
    Close-ModernDialog $search
    $row=Find-Named (Find-Id $left 'NavigationFileList') 'ff-modern-file.txt'
    $row.SetFocus()
    $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-Modern $main 'RibbonTabShare'
    Invoke-Modern $main 'RibbonQuickShare'
    $handoff=Open-ModernDialog 'Quick Share' 'QuickShareDragSelection'
    if(-not (Find-Named (Find-Id $handoff 'QuickShareDragSelection') 'ff-modern-file.txt')){throw 'Quick Share handoff omitted selected file.'}
    Save-Window $handoff 'quick-share-handoff-ru.png'
    Close-ModernDialog $handoff
    Write-Host 'PASS: Quick Share fallback exposes the actual selection without an installed shell extension.'
    Invoke-Modern $main 'RibbonTabHome'
    if ((Find-Id $main 'RibbonTabHome').Current.Name -ne 'Главная') {throw 'Ribbon Home translation is incorrect.'}
    Save-Window $main 'ribbon-home-ru.png'
    # Test the non-destructive rename preview, then cancel. Swap/rollback are covered by engine tests.
    $row=Find-Named (Find-Id $left 'NavigationFileList') 'ff-modern-file.txt'
    $row.SetFocus()
    $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-Modern $main 'RibbonBatchRename'
    $rename=Open-ModernDialog 'Массовое переименование' 'BatchResults'
    Set-ModernText $rename 'BatchTemplate' 'ff-modern-renamed'
    Wait-Until { Find-Named (Find-Id $rename 'BatchResults') 'ff-modern-renamed.txt' } 'Batch rename preview missing.'
    Save-Window $rename 'batch-rename-ru.png'
    Close-ModernDialog $rename
    if (-not (Test-Path (Join-Path $fixture 'ff-modern-file.txt'))) {throw 'Cancelled rename changed source.'}
    Invoke-Modern $main 'RibbonCopyToOtherPanel'
    $prepare=Open-ModernDialog 'Копирование или перемещение' 'TransferDestinationPath'
    Set-ModernText $prepare 'TransferDestinationPath' $modernDestination
    Set-ModernText $prepare 'TransferIncludeMasks' '*.txt'
    $verify=Find-Id $prepare 'TransferVerifySha256'
    $verify.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Save-Window $prepare 'transfer-preparation-ru.png'
    Invoke-Modern $prepare 'TransferStart'
    $arrival=Join-Path $modernDestination 'ff-modern-file.txt'
    Wait-Until { (Test-Path $arrival) -and (Get-Content -Raw $arrival).Contains('ff-modern-preview-sentinel') } 'Prepared transfer did not copy fixture.' 35
    if ((Get-FileHash $arrival).Hash -ne (Get-FileHash (Join-Path $fixture 'ff-modern-file.txt')).Hash) {throw 'Prepared copy hash mismatch.'}
    Wait-Until { $candidate=[SmokeWindow]::FindWindow([IntPtr]::Zero,'Сведения о передаче'); $candidate -ne [IntPtr]::Zero } 'Transfer details missing.' 10
    $detailsHwnd=[SmokeWindow]::FindWindow([IntPtr]::Zero,'Сведения о передаче')
    $details=[System.Windows.Automation.AutomationElement]::FromHandle($detailsHwnd)
    Save-Window $details 'transfer-details-ru.png'
    Close-ModernDialog $details
    Wait-Row $left 'ff-modern-speed.bin'
    $row=Find-Named (Find-Id $left 'NavigationFileList') 'ff-modern-speed.bin'
    $row.SetFocus()
    $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-Modern $main 'RibbonCopyToOtherPanel'
    $prepare=Open-ModernDialog 'Копирование или перемещение' 'TransferDestinationPath'
    Set-ModernText $prepare 'TransferDestinationPath' $modernDestination
    Set-ModernText $prepare 'TransferRateLimit' '1024'
    Invoke-Modern $prepare 'TransferStart'
    $details=Open-ModernDialog 'Сведения о передаче' 'TransferMeasuredSpeed'
    Wait-Until {
        $speed=Find-Id $details 'TransferMeasuredSpeed'
        $speed -and $speed.Current.Name -notin @('','—','--')
    } 'No measured transfer rate appeared.' 20
    Wait-Until {
        $grid=Find-Id $details 'TransferActiveFiles'
        $grid -and -not $grid.Current.IsOffscreen -and $grid.Current.BoundingRectangle.Height -ge 45
    } 'Live per-file grid has no visible viewport.' 5
    Start-Sleep -Milliseconds 500
    Save-Window $details 'transfer-live-ru.png'
    $arrivedLarge=Join-Path $modernDestination 'ff-modern-speed.bin'
    Wait-Until {
        (Test-Path $arrivedLarge) -and (Get-Item $arrivedLarge).Length -eq 8MB -and
        (Find-Id $details 'TransferMeasuredPercent').Current.Name -match '100'
    } 'Rate-limited transfer did not complete.' 45
    if ((Get-FileHash $arrivedLarge).Hash -ne (Get-FileHash $large).Hash) {throw 'Rate-limited copy hash mismatch.'}
    Wait-Until {
        $grid=Find-Id $details 'TransferFinishedFiles'
        $grid -and -not $grid.Current.IsOffscreen -and $grid.Current.BoundingRectangle.Height -ge 45
    } 'Finished per-file grid has no visible viewport.' 5
    Save-Window $details 'transfer-complete-ru.png'
    Close-ModernDialog $details
    Write-Host 'PASS: real rate-limited 8 MiB transfer, live measured speed and verified arrival.'
    Write-Host 'PASS: embedded preview, folder tree, advanced search, rename preview and verified prepared copy.'
    Set-CommandMode $main 'Компактная панель'
    Wait-Until { $null -eq (Find-Id $main 'RibbonTabView') } 'Compact mode did not hide ribbon.'
    if (-not [SmokeWindow]::PostMessage($mainHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero) -or
        -not $process.WaitForExit(30000) -or $process.ExitCode -ne 0) {throw 'Ribbon app did not exit cleanly.'}
    $persisted=Get-Content -Raw (Join-Path $data 'settings.json') | ConvertFrom-Json
    if ($persisted.UseRibbon -ne $false) {throw 'Compact-mode setting was not persisted.'}
    Write-Host 'PASS: actual ribbon, collapse/expand, column chooser and persisted compact switch.'
    # Reopen the same portable in the dark theme and verify the actual command surface.
    Set-ItemProperty -Path $themeKey -Name AppsUseLightTheme -Value 0
    # Do not edit the persisted mode. Recovery must work after a real restart.
    $process=Start-Process -FilePath $exe -WorkingDirectory $unpacked -PassThru
    $main=$null
    Wait-Until {
        $process.Refresh()
        if ($process.HasExited) { throw "Dark ribbon app exited: $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne 0) {
            $script:darkMain=[System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            return $null -ne (Find-Id $script:darkMain 'CommandModeSelector')
        }
        return $false
    } 'Dark ribbon controls not found.' 40
    $main=$script:darkMain
    $mainHwnd=[IntPtr]$main.Current.NativeWindowHandle
    [void][SmokeWindow]::ShowWindow($mainHwnd,3)
    [void][SmokeWindow]::SetForegroundWindow($mainHwnd)
    if(Find-Id $main 'RibbonTabView'){throw 'Compact mode did not survive restart.'}
    Set-CommandMode $main 'Развёрнутая лента'
    Wait-Until {Find-Id $main 'RibbonTabHome'} 'Could not recover ribbon after restart.'
    Wait-Until { $button=Find-Id $main 'QuickCommandNewFolder';$button -and -not $button.Current.IsOffscreen } 'Customized quick command did not survive restart.'
    $quickSettings=Get-Content -Raw (Join-Path $data 'settings.json') | ConvertFrom-Json
    if(@($quickSettings.NavigationQuickCommands)[0] -ne 'NewFolder'){throw 'Quick toolbar order did not persist.'}
    Write-Host 'PASS: customized quick toolbar survives restart.'

    Save-Window $main 'ribbon-home-dark-ru.png'
    Invoke-Modern $main 'RibbonTabView'
    Wait-Until { $null -ne (Find-Id $main 'RibbonChooseColumns') } 'Dark View commands missing.'
    Save-Window $main 'ribbon-view-dark-ru.png'
    if (-not [SmokeWindow]::PostMessage($mainHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero) -or
        -not $process.WaitForExit(30000) -or $process.ExitCode -ne 0) {throw 'Dark ribbon app did not exit cleanly.'}
    Write-Host 'PASS: new ribbon renders in both Windows color themes.'
    # Explicit maintenance from the real manager. Isolated integration state
    # enables the existing agent/worker, but never changes registry verbs.
    $maintenance=Join-Path $data 'maintenance-test'
    New-Item -ItemType Directory $maintenance | Out-Null
    $env:FILEFLUSS_INTEGRATION_TEST_STATE=$maintenance
    $integrationSettings=Join-Path $maintenance 'dialog-integration.json'
    [IO.File]::WriteAllText($integrationSettings,'{"Enabled":true,"OpenDialogs":true,"SaveDialogs":true,"FolderDialogs":true,"Prewarm":true}',[Text.UTF8Encoding]::new($false))
    $maintenanceLog=Join-Path $maintenance 'dialog-integration\integration.log'
    function Start-MaintenanceManager {
        $script:process=Start-Process -FilePath $exe -WorkingDirectory $unpacked -PassThru
        Wait-Until {
            $process.Refresh()
            if($process.HasExited){throw "Maintenance manager exited: $($process.ExitCode)"}
            if($process.MainWindowHandle -eq 0){return $false}
            $script:main=[System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            return $null -ne (Find-Id $main 'CommandModeSelector')
        } 'Maintenance manager did not start.' 40
        $script:mainHwnd=[IntPtr]$main.Current.NativeWindowHandle
    }
    function Check-LocalUpdateMenu {
        Set-CommandMode $main 'Компактная панель'
        $help=Find-Named $main 'Справка'
        if(-not $help){throw 'Help menu unavailable for local update.'}
        $help.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $local=Find-Id $main 'InstallUpdateFromFile'
        if(-not $local -or $local.Current.Name -ne 'Установить обновление из файла…'){throw 'Localized local update action unavailable.'}
        $local.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Until {
            $handle=[SmokeWindow]::FindWindow([IntPtr]::Zero,'Установить обновление из файла…')
            if($handle -eq [IntPtr]::Zero){return $false}
            $ownerPid=[uint32]0
            [void][SmokeWindow]::GetWindowThreadProcessId($handle,[ref]$ownerPid)
            if($ownerPid -ne [uint32]$process.Id){return $false}
            $script:localUpdateHwnd=$handle
            return $true
        } 'Local update file dialog was not displayed.' 15
        if(-not [SmokeWindow]::PostMessage($localUpdateHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Could not cancel local update dialog.'}
        Wait-Until { [SmokeWindow]::FindWindow([IntPtr]::Zero,'Установить обновление из файла…') -eq [IntPtr]::Zero } 'Local update dialog did not close.' 15
        if($process.HasExited){throw 'Manager exited on local update cancellation.'}
        Write-Host 'PASS: localized local update action opens and cancels its own file dialog.'
    }
    function Confirm-Prepare {
        Set-CommandMode $main 'Компактная панель'
        $help=Find-Named $main 'Справка'
        if(-not $help){throw 'Help menu unavailable.'}
        $help.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $prepare=Find-Id $main 'PrepareForUpdate'
        if(-not $prepare){throw 'Prepare for update menu action unavailable.'}
        # UIA invocation is asynchronous; use a separate modal confirmation.
        $prepare.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Until {
            $handle=[SmokeWindow]::FindWindow([IntPtr]::Zero,'Подготовить к обновлению')
            if($handle -eq [IntPtr]::Zero){return $false}
            $ownerPid=[uint32]0
            [void][SmokeWindow]::GetWindowThreadProcessId($handle,[ref]$ownerPid)
            if($ownerPid -ne [uint32]$process.Id){return $false}
            $script:confirmWindow=[System.Windows.Automation.AutomationElement]::FromHandle($handle)
            return $null -ne $confirmWindow
        } 'Prepare confirmation was not displayed.' 15
        $condition=[System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Подготовить к обновлению'),
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))
        $confirm=$confirmWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        if(-not $confirm){throw 'Prepare confirmation button unavailable.'}
        $confirm.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        if(-not $process.WaitForExit(45000) -or $process.ExitCode -ne 0){throw 'Manager did not finish update preparation normally.'}
        Wait-Until { -not @(Get-Process FileFluss -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $exe}).Count } 'Background FileFluss processes did not exit.' 10
        $paused=Get-Content $integrationSettings -Raw|ConvertFrom-Json
        if($paused.Enabled -or -not (Test-Path (Join-Path $maintenance 'portable-update-resume.json'))){throw 'Integration resume intent not retained.'}
    }
    Start-MaintenanceManager
    Wait-Until { (Test-Path $maintenanceLog) -and ((Get-Content -Raw $maintenanceLog) -match 'Prepared dialog worker is ready; pid=') } 'Resident preparation did not start.' 30
    Check-LocalUpdateMenu
    Confirm-Prepare
    Start-MaintenanceManager
    Wait-Until {
        $restored=Get-Content $integrationSettings -Raw|ConvertFrom-Json
        $restored.Enabled -and $restored.Prewarm -and -not (Test-Path (Join-Path $maintenance 'portable-update-resume.json'))
    } 'Integration preferences were not restored after restarting manager.' 20
    Confirm-Prepare
    Remove-Item Env:FILEFLUSS_INTEGRATION_TEST_STATE
    Write-Host 'PASS prepare for update exits resident components and restores integration intent after restart.'
    $log = Join-Path $data 'logs\errors.log'
    if (Test-Path $log) { Copy-Item $log (Join-Path $Evidence 'errors.log'); throw 'Application recorded startup/runtime errors.' }
    @{status='PASS';archive=(Get-FileHash $Archive -Algorithm SHA256).Hash;language='ru';sidebarCapacity=$true;darkCapacityPixels=$true;favoritesDragDrop=$true;navigationTabs=$true;tabRestart=$true;ribbonSmoke=$true;modernizationUi=$true;verifiedCopy=$true;liveRateCopy=$true;visibleFileGrids=$true;darkRibbon=$true;modeRoundTrip=$true;portableMaintenance=$true;localUpdatePicker=$true;compactHeader=$true;unifiedTree=$true;quickShareHandoff=$true;inlineFolderSearch=$true;globalAddress=$true;customQuickToolbar=$true;sideMouseHistory=$true;activePane=$true;selectionContrast=$true;mergedShellCascades=[bool]$ShellFixture;providers=@('Yandex Disk','SMB','NFS');exitCode=0;commit=$env:GITHUB_SHA} | ConvertTo-Json | Set-Content (Join-Path $Evidence 'receipt.json')
} catch {
    $failure=$_
    if ($main) { try { Save-Window $main 'smoke-failure.png' } catch { Write-Host ('Failure screenshot unavailable: ' + $_.Exception.Message) } }
    $failure | Out-String | Set-Content (Join-Path $Evidence 'smoke-error.txt')
    Write-Host "SMOKE FAILED: $($failure.Exception.Message)"
    throw $failure
} finally {
    Remove-Item Env:FILEFLUSS_INTEGRATION_TEST_STATE -ErrorAction SilentlyContinue
    foreach($key in $shellTestKeys){Remove-Item $key -Recurse -Force -ErrorAction SilentlyContinue}
    if($shellTestKeys.Count -gt 0){[SmokeWindow]::SHChangeNotify(0x08000000,0,[IntPtr]::Zero,[IntPtr]::Zero)}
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
