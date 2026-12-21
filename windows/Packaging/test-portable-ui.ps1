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
    Save-Window $main 'main-ru.png'
    $add = Find-Named $main 'Добавить облачный аккаунт…'
    if (-not $add) { throw 'Add account button missing.' }
    $add.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $deadline = (Get-Date).AddSeconds(10)
    $dialog = $null
    $pidCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$process.Id)
    do {
        Start-Sleep -Milliseconds 300
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$pidCondition)
        foreach ($window in $windows) {
            if ((Find-Named $window 'Yandex Disk') -and (Find-Named $window 'SMB') -and (Find-Named $window 'NFS')) { $dialog = $window; break }
        }
    } while ($null -eq $dialog -and (Get-Date) -lt $deadline)
    if (-not $dialog) { throw 'Account picker does not expose all three new providers.' }
    Save-Window $dialog 'account-picker.png'
    $dialog.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    $process.Refresh()
    if (-not $process.CloseMainWindow()) { throw 'Main window cannot be closed.' }
    if (-not $process.WaitForExit(20000)) { throw 'FileFluss did not shut down.' }
    if ($process.ExitCode -ne 0) { throw "Unexpected exit code $($process.ExitCode)" }
    $log = Join-Path $data 'logs\errors.log'
    if (Test-Path $log) { Copy-Item $log (Join-Path $Evidence 'errors.log'); throw 'Application recorded startup/runtime errors.' }
    @{status='PASS';archive=(Get-FileHash $Archive -Algorithm SHA256).Hash;language='ru';providers=@('Yandex Disk','SMB','NFS');exitCode=0;commit=$env:GITHUB_SHA} | ConvertTo-Json | Set-Content (Join-Path $Evidence 'receipt.json')
} finally {
    if ($process -and -not $process.HasExited) { Stop-Process -Id $process.Id -Force }
    if (Test-Path $data) { Remove-Item -LiteralPath $data -Recurse -Force }
    if (Test-Path $unpacked) { Remove-Item -LiteralPath $unpacked -Recurse -Force }
}
