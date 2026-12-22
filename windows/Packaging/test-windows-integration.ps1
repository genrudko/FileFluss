# Genuine common dialogs in an independent fixture, on a disposable runner.
# No production registry verbs, login-start entries or global shortcut are changed.
param([Parameter(Mandatory=$true)][string]$Archive,[Parameter(Mandatory=$true)][string]$Fixture,[Parameter(Mandatory=$true)][string]$Evidence)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Disposable GitHub-hosted CI runner required.'}
$Evidence=(New-Item -ItemType Directory -Force $Evidence).FullName
$Fixture=(Resolve-Path $Fixture).Path
$root=Join-Path $env:RUNNER_TEMP ('ff-integration-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $root | Out-Null
Expand-Archive -LiteralPath $Archive -DestinationPath $root
$exe=(Get-ChildItem $root -Filter FileFluss.exe -Recurse | Select-Object -First 1).FullName
if(-not $exe){throw 'Portable FileFluss executable missing.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -AssemblyName System.Drawing,System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class IntegrationSmoke {
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls,string title);
 [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,uint attr,out int value,int size);
 [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd,out uint color,out byte alpha,out uint flags);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
 public static bool Hidden(IntPtr hwnd) {
  int value; uint color,flags; byte alpha;
  return DwmGetWindowAttribute(hwnd,14,out value,4)==0 && value!=0 ||
    GetLayeredWindowAttributes(hwnd,out color,out alpha,out flags) && (flags&2)!=0 && alpha==0;
 }
}
'@
function Wait-Until([scriptblock]$condition,[string]$failure,[int]$seconds=30) {
 $until=(Get-Date).AddSeconds($seconds)
 do { try {if(& $condition){return}} catch [System.Windows.Automation.ElementNotAvailableException] {} ; Start-Sleep -Milliseconds 150 } while((Get-Date) -lt $until)
 throw $failure
}
function Find-Id($element,[string]$id,[bool]$children=$false){
 $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
 $scope=if($children){[System.Windows.Automation.TreeScope]::Children}else{[System.Windows.Automation.TreeScope]::Descendants}
 $element.FindFirst($scope,$condition)
}
function Invoke-Control($element,[string]$id){
 $control=Find-Id $element $id
 if(-not $control){throw "Control missing: $id"}
 $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Read-Json([string]$path){Get-Content -Raw -LiteralPath $path | ConvertFrom-Json}
function Take-Window($element,[string]$path) {
 $r=$element.Current.BoundingRectangle
 if($r.Width -lt 10 -or $r.Height -lt 10){throw 'Picker has no visible bounds.'}
 $b=New-Object System.Drawing.Bitmap([int]$r.Width,[int]$r.Height)
 try{$g=[System.Drawing.Graphics]::FromImage($b);try{$g.CopyFromScreen([int]$r.X,[int]$r.Y,0,0,$b.Size)}finally{$g.Dispose()};$b.Save($path,[System.Drawing.Imaging.ImageFormat]::Png)}finally{$b.Dispose()}
}
function Start-Fixture([string]$dir,[string]$mode,[string]$case,[string]$title){
 $arguments='"'+$dir+'" "'+$mode+'" "'+$case+'" "'+$title+'"'
 $launcher=Start-Process -FilePath $Fixture -ArgumentList ('--ordinary-fixture '+$arguments) -PassThru
 if(-not $launcher.WaitForExit(20000)){Stop-Process -Id $launcher.Id -Force;throw 'Ordinary fixture launcher timed out.'}
 if($launcher.ExitCode -ne 0){throw "Ordinary fixture launcher failed: $($launcher.ExitCode)"}
 $ready=Join-Path $case 'ready.json'
 Wait-Until {Test-Path $ready} 'Ordinary fixture failed to report identity.'
 $identity=Read-Json $ready
 $script:fixtureProc=Get-Process -Id $identity.Pid
 if($identity.Integrity -ne 8192){throw 'Fixture is not an ordinary medium-integrity caller.'}
 Write-Host "Ordinary fixture integrity: $($identity.Integrity)"
 return $identity
}
$results=@()
$timings=@()
try{
 foreach($scenario in @('open','multi','save','folder','cancel','native','recover','disabled','open-warm','save-warm')){
    $mode=$scenario -replace '-warm$',''
    $prewarm=$scenario -eq 'multi' -or $scenario.EndsWith('-warm')
    $warmPid=0;$warmBytes=0;$visibleMs=$null;$passiveCount=0
    $case=New-Item -ItemType Directory (Join-Path $root $scenario)
    $state=New-Item -ItemType Directory (Join-Path $case.FullName 'integration-state')
    $dir=New-Item -ItemType Directory (Join-Path $case.FullName 'files')
    $file=Join-Path $dir.FullName 'first.txt';$other=Join-Path $dir.FullName 'second.txt'
    Set-Content -LiteralPath $file 'first';Set-Content -LiteralPath $other 'second'
    $child=(New-Item -ItemType Directory (Join-Path $dir.FullName 'chosen-folder')).FullName
    $title='FileFluss fixture '+$mode+' '+[guid]::NewGuid().ToString('N')
    $fixtureProc=$null;$agent=$null;$native=[IntPtr]::Zero
    $env:FILEFLUSS_INTEGRATION_TEST_STATE=$state.FullName
    $env:FILEFLUSS_INTEGRATION_TEST_WINDOW='1'
    try {
      $fixtureMode=if($mode -in @('multi','save','folder')){$mode}else{'open'}
      $identity=Start-Fixture $dir.FullName $fixtureMode $case.FullName $title
      $env:FILEFLUSS_INTEGRATION_DIALOG_TEST_ONLY_PROCESS=[string]$identity.Pid
      $env:FILEFLUSS_INTEGRATION_FIXTURE_STARTED=[string]$identity.Started
      [IO.File]::WriteAllText((Join-Path $state.FullName 'dialog-integration.json'),(@{Enabled=$true;OpenDialogs=($mode -ne 'disabled');SaveDialogs=$true;FolderDialogs=$true;Prewarm=$prewarm} | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
      $agent=Start-Process -FilePath $exe -ArgumentList '--dialog-agent' -PassThru
      $integrationLog=Join-Path $state.FullName 'dialog-integration\integration.log'
      if($prewarm){
        Wait-Until { (Test-Path $integrationLog) -and ((Get-Content $integrationLog -Raw) -match 'Prepared dialog worker is ready; pid=(\d+)') } 'Prepared dialog worker did not report readiness.' 30
        $warmPid=[int]([regex]::Match((Get-Content $integrationLog -Raw),'Prepared dialog worker is ready; pid=(\d+)').Groups[1].Value)
        $warmBytes=(Get-Process -Id $warmPid).WorkingSet64
      }
      New-Item -ItemType File (Join-Path $case.FullName 'show') | Out-Null
      Wait-Until {$script:native=[IntegrationSmoke]::FindWindow('#32770',$title);$script:native -ne [IntPtr]::Zero} "Native dialog did not appear: $mode"
      $visibleClock=[Diagnostics.Stopwatch]::StartNew()
      [uint32]$owner=0;[void][IntegrationSmoke]::GetWindowThreadProcessId($native,[ref]$owner)
      if($owner -ne $identity.Pid){throw 'Native dialog is not the owned fixture.'}
      if($mode -eq 'disabled'){
        Start-Sleep -Seconds 4
        if([IntegrationSmoke]::Hidden($native)){throw 'Disabled Open mode replaced its dialog.'}
        [void][IntegrationSmoke]::PostMessage($native,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
      }else{
        Wait-Until {
          $script:picker=Find-Id ([System.Windows.Automation.AutomationElement]::RootElement) 'FileFlussNativeDialogProxy' $true
          $script:picker -and [IntegrationSmoke]::Hidden($native)
        } "Native dialog was not replaced: $mode" 45
        $visibleMs=$visibleClock.ElapsedMilliseconds
        $leaseFile=Get-ChildItem (Join-Path $state.FullName 'dialog-integration\sessions') -Filter '*.json' | Select-Object -First 1
        $lease=Read-Json $leaseFile.FullName
        if($lease.NativeWindow -ne $native.ToInt64() -or $lease.NativeProcess -ne $identity.Pid -or $picker.Current.ProcessId -ne $lease.WorkerProcess){throw 'Recovery lease does not identify the exact fixture and picker.'}
        if($prewarm -and $lease.WorkerProcess -ne $warmPid){throw 'Ready prepared worker was not used.'}
        $workingSet=(Get-Process -Id $lease.WorkerProcess).WorkingSet64
        $timings+=@{scenario=$scenario;prewarm=$prewarm;observedNativeToPickerMs=$visibleMs;pollIntervalMs=150;preparedWorkerBytes=$warmBytes;activeWorkerBytes=$workingSet}
        $timings | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Evidence 'timings.json')
        $accept=Find-Id $picker 'PickerAccept'
        $name=Find-Id $picker 'PickerNameBox'
        if(-not $name){throw 'Picker filename control missing.'}
        if($scenario -eq 'open'){
          $picker.SetFocus()
          Start-Sleep -Milliseconds 350
          Take-Window $picker (Join-Path $Evidence 'native-open.png')
          $tabCondition=[System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty,'PickerTabSelect')
          $tabs=@($picker.FindAll([System.Windows.Automation.TreeScope]::Descendants,$tabCondition))
          if($tabs.Count -ne 1 -or $tabs[0].Current.ItemStatus -ne 'Selected tab'){throw 'Initial picker tab state missing.'}
          Invoke-Control $picker 'PickerNewTab'
          Wait-Until {
            $script:pickerTabs=@($picker.FindAll([System.Windows.Automation.TreeScope]::Descendants,$tabCondition))
            $script:pickerTabs.Count -eq 2 -and $script:pickerTabs[1].Current.ItemStatus -eq 'Selected tab'
          } 'New picker tab not visibly selected.'
          $pickerTabs[0].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
          Wait-Until {
            $script:pickerTabs=@($picker.FindAll([System.Windows.Automation.TreeScope]::Descendants,$tabCondition))
            $script:pickerTabs.Count -eq 2 -and $script:pickerTabs[0].Current.ItemStatus -eq 'Selected tab' -and $script:pickerTabs[1].Current.ItemStatus -ne 'Selected tab'
          } 'Picker selected tab did not follow navigation.'
          $fileCondition=[System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,'first.txt')
          Wait-Until {
            $script:chosenRow=(Find-Id $picker 'PickerFiles').FindFirst([System.Windows.Automation.TreeScope]::Descendants,$fileCondition)
            $script:chosenRow -and $script:chosenRow.Current.IsEnabled
          } 'Picker file row missing.'
          $chosenRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
          $valuePattern=[System.Windows.Automation.ValuePattern]::Pattern
          Wait-Until { $accept.Current.IsEnabled -and $name.GetCurrentPattern($valuePattern).Current.Value -match 'first\.txt' } 'Picker selected row did not set the name.'
          $hidden=Find-Id $picker 'PickerHiddenToggle'
          $hidden.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
          Wait-Until {
            $script:chosenRow=(Find-Id $picker 'PickerFiles').FindFirst([System.Windows.Automation.TreeScope]::Descendants,$fileCondition)
            $script:chosenRow -and $script:chosenRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
          } 'Rebuilding the file list lost its visible selection.'
          Invoke-Control $picker 'PickerRefresh'
          Wait-Until {
            $script:chosenRow=(Find-Id $picker 'PickerFiles').FindFirst([System.Windows.Automation.TreeScope]::Descendants,$fileCondition)
            $script:chosenRow -and $script:chosenRow.Current.IsEnabled -and
              $script:chosenRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected -and
              $accept.Current.IsEnabled -and $name.GetCurrentPattern($valuePattern).Current.Value -match 'first\.txt'
          } 'Explicit refresh lost the visible or logical choice.'
          Take-Window $picker (Join-Path $Evidence 'native-selected.png')
          $chosenRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).RemoveFromSelection()
          Wait-Until { -not $accept.Current.IsEnabled -and [string]::IsNullOrEmpty($name.GetCurrentPattern($valuePattern).Current.Value) } 'Deselected file remains an invisible accepted choice.'
          Write-Host 'PASS: picker selected tab, visible file selection across refresh, and explicit deselection.'
        }
        switch($mode){
          'recover' {
            $worker=Get-Process -Id $lease.WorkerProcess
            if($worker.Path -ne $exe -or $worker.StartTime.ToUniversalTime().Ticks -ne $lease.WorkerStarted){throw 'Worker identity changed.'}
            Stop-Process -Id $worker.Id -Force
            Wait-Until {[IntegrationSmoke]::IsWindow($native) -and -not [IntegrationSmoke]::Hidden($native)} 'Guardian did not restore the original dialog.' 15
            [void][IntegrationSmoke]::PostMessage($native,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
          }
          'native' {
            Invoke-Control $picker 'UseNativeDialog'
            Wait-Until {[IntegrationSmoke]::IsWindow($native) -and -not [IntegrationSmoke]::Hidden($native)} 'Use Windows did not restore the original.'
            [void][IntegrationSmoke]::PostMessage($native,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
          }
          'cancel' {Invoke-Control $picker 'PickerCancel'}
          default {
            $text=switch($mode){'multi' {'"'+$file+'" "'+$other+'"'} 'save' {Join-Path $dir.FullName 'new-result.txt'} 'folder' {$child} default {$file}}
            $name.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text)
            Wait-Until {$accept.Current.IsEnabled} 'Picker did not accept the requested path.'
            if($mode -eq 'save'){
              $types=Find-Id $picker 'PickerFileTypes'
              if(-not $types){throw 'File type control missing.'}
              $name.SetFocus()
              $clock=[Diagnostics.Stopwatch]::StartNew()
              $samples=0
              while($clock.ElapsedMilliseconds -lt 6500){
                if(-not $types.Current.IsEnabled -or -not $accept.Current.IsEnabled){throw 'Passive refresh disabled Save or its file type selector.'}
                $samples++
                Start-Sleep -Milliseconds 40
              }
              Write-Host "PASS stable Save controls: $samples samples over $($clock.ElapsedMilliseconds) ms"
              Take-Window $picker (Join-Path $Evidence ("save-stable-"+$scenario+".png"))
            }
            $accept.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
          }
        }
      }
      $out=Join-Path $case.FullName 'result.json'
      Wait-Until {Test-Path $out} "Calling application did not receive a result: $mode" 40
      $actual=Read-Json $out
      if($mode -in @('cancel','native','recover','disabled')){
        if($actual.Accepted){throw "Unexpected accepted result: $mode"}
      }else{
        if(-not $actual.Accepted){throw "Expected accepted result: $mode"}
        $expected=switch($mode){'multi' {@($file,$other)} 'save' {Join-Path $dir.FullName 'new-result.txt'} 'folder' {$child} default {$file}}
        if(((@($actual.Paths) | Sort-Object) -join '|') -ne ((@($expected) | Sort-Object) -join '|')){throw "Incorrect result for $mode : $($actual.Paths -join '|')"}
        if($mode -eq 'save' -and (Test-Path (Join-Path $dir.FullName 'new-result.txt'))){throw 'Picker created the save target.'}
      }
      if($mode -eq 'save'){
        Wait-Until { (Test-Path $integrationLog) -and ((Get-Content $integrationLog -Raw) -match 'Passive option refreshes: (\d+)') } 'Passive option refresh count missing.' 10
        $passiveCount=[int]([regex]::Match((Get-Content $integrationLog -Raw),'Passive option refreshes: (\d+)').Groups[1].Value)
        if($passiveCount -lt 2){throw 'Flicker test did not cover two passive option refreshes.'}
      }
      $results+=@{Mode=$scenario;Pass=$true;Accepted=$actual.Accepted;PassiveRefreshes=$passiveCount}
      $results | ConvertTo-Json | Set-Content (Join-Path $Evidence 'results.json')
      Write-Host "PASS native $scenario"
    }finally{
      if($native -ne [IntPtr]::Zero -and [IntegrationSmoke]::IsWindow($native)){[void][IntegrationSmoke]::PostMessage($native,0x10,[IntPtr]::Zero,[IntPtr]::Zero)}
      $recovery=Start-Process -FilePath $exe -ArgumentList '--dialog-recover' -PassThru
      if(-not $recovery.WaitForExit(15000)){Stop-Process -Id $recovery.Id -Force}
      if($agent -and -not $agent.WaitForExit(5000)){Stop-Process -Id $agent.Id -Force}
      if($fixtureProc -and -not $fixtureProc.WaitForExit(5000)){Stop-Process -Id $fixtureProc.Id -Force}
      Copy-Item $state.FullName (Join-Path $Evidence $scenario) -Recurse -Force
      if(Test-Path (Join-Path $case.FullName 'error.txt')){Copy-Item (Join-Path $case.FullName 'error.txt') (Join-Path $Evidence ($scenario+'-error.txt'))}
    }
 }
}finally{
 Remove-Item Env:FILEFLUSS_INTEGRATION_TEST_STATE,Env:FILEFLUSS_INTEGRATION_TEST_WINDOW,Env:FILEFLUSS_INTEGRATION_DIALOG_TEST_ONLY_PROCESS,Env:FILEFLUSS_INTEGRATION_FIXTURE_STARTED -ErrorAction SilentlyContinue
}
