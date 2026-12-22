# Same production updater/transaction sources compiled in a separate disposable
# fixture with an ephemeral verification key. No production trust or keys change.
param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Disposable GitHub-hosted CI runner required.'}
$Evidence=(New-Item -ItemType Directory -Force $Evidence).FullName
$windows=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$work=New-Item -ItemType Directory (Join-Path $env:RUNNER_TEMP ('ff-update-fixture-'+[guid]::NewGuid().ToString('N')))
$key=[Security.Cryptography.RSA]::Create(2048)
$utf8=[Text.UTF8Encoding]::new($false)
$results=@()
function Save-Json($path,$value){[IO.File]::WriteAllText($path,($value|ConvertTo-Json -Depth 10 -Compress),$utf8)}
function State($path){if(Test-Path $path){return (Get-Content -Raw $path|ConvertFrom-Json).state};return ''}
try{
    $helperSrc=New-Item -ItemType Directory (Join-Path $work.FullName 'helper-src')
    Copy-Item (Join-Path $windows 'src\FileFluss.Updater\Program.cs') $helperSrc.FullName
    foreach($name in @('PortableUpdateManifest.cs','PortableUpdatePackage.cs','UpdateVerificationException.cs')){
        Copy-Item (Join-Path $windows "src\FileFluss.Core\Updates\$name") $helperSrc.FullName
    }
    $public=[Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())
    $fixtureTrust='namespace FileFluss.Core.Updates; public static class PortableUpdateTrust {public const string PublicKeySpki = "'+$public+'";public const string FeedBase = "https://fixture.invalid/";}'
    [IO.File]::WriteAllText((Join-Path $helperSrc.FullName 'PortableUpdateTrust.cs'),$fixtureTrust,$utf8)
    [IO.File]::WriteAllText((Join-Path $helperSrc.FullName 'FixtureUpdater.csproj'),'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><AssemblyName>FileFluss.Updater</AssemblyName><PublishSingleFile>true</PublishSingleFile><IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract><SelfContained>true</SelfContained><DebugType>none</DebugType></PropertyGroup></Project>',$utf8)
    $helperOut=Join-Path $work.FullName 'helper'
    & dotnet publish (Join-Path $helperSrc.FullName 'FixtureUpdater.csproj') -c Release -r win-x64 -o $helperOut
    if($LASTEXITCODE){throw 'Fixture updater build failed.'}
    $appOut=Join-Path $work.FullName 'fixture-app'
    & dotnet publish (Join-Path $windows 'tests\PortableUpdateFixture\PortableUpdateFixture.csproj') -c Release -r win-x64 --self-contained false -o $appOut
    if($LASTEXITCODE){throw 'Fixture app build failed.'}
    function Make-Package($path,$version,$fails){
        New-Item -ItemType Directory $path|Out-Null
        Copy-Item (Join-Path $appOut '*') $path -Recurse
        Copy-Item (Join-Path $helperOut 'FileFluss.Updater.exe') $path
        [IO.File]::WriteAllText((Join-Path $path 'FileFluss.Core.dll'),'fixture core '+$version,$utf8)
        [IO.File]::WriteAllText((Join-Path $path 'FileFluss.Native.dll'),'fixture native '+$version,$utf8)
        if($fails){[IO.File]::WriteAllText((Join-Path $path 'fixture-start-failure.txt'),'fixture only',$utf8)}
        & (Join-Path $PSScriptRoot 'write-portable-inventory.ps1') -Folder $path -Version $version -Architecture x64
    }
    foreach($scenario in @('success','rollback','tampered','no-permit')){
        $case=New-Item -ItemType Directory (Join-Path $work.FullName $scenario)
        $root=Join-Path $case.FullName 'FileFluss'
        $txn=Join-Path $case.FullName ('.FileFluss-update-'+[guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory $txn|Out-Null
        $next=Join-Path $txn 'next'
        Make-Package $root '1.0.0-rc.7' $false
        Make-Package $next '1.0.0-rc.8' ($scenario -eq 'rollback')
        $archive=Join-Path $txn 'package.zip'
        $zip=[IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
        try{
            foreach($file in Get-ChildItem $next -File -Recurse){
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$file.FullName.Substring($next.Length+1).Replace('\','/'))
            }
        }finally{$zip.Dispose()}
        $payload=$utf8.GetBytes((@{format=1;product='FileFluss.Windows.Portable';version='1.0.0-rc.8';channel='rc';architecture='x64';file='FileFluss-1.0.0-rc.8-x64-portable.zip';bytes=(Get-Item $archive).Length;sha256=(Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant();commit=('b'*40);qualifiedRun=1;notes='disposable qualification fixture'}|ConvertTo-Json -Compress))
        $sig=$key.SignData($payload,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
        Save-Json (Join-Path $txn 'manifest.json') @{payload=[Convert]::ToBase64String($payload);signature=[Convert]::ToBase64String($sig)}
        $stop=Join-Path $case.FullName 'stop.txt'
        $profile=Join-Path $case.FullName 'settings.json'
        [IO.File]::WriteAllText($profile,'{"settings":"retained outside the installation"}',$utf8)
        $old=Start-Process -FilePath (Join-Path $root 'FileFluss.exe') -ArgumentList ('--wait "'+$stop+'"') -WorkingDirectory $case.FullName -PassThru
        $nonce=[guid]::NewGuid().ToString('N')
        Save-Json (Join-Path $txn 'request.json') @{Installation=$root;OldVersion='1.0.0-rc.7';NewVersion='1.0.0-rc.8';Channel='rc';Architecture='x64';ParentPid=$old.Id;ParentStarted=$old.StartTime.ToUniversalTime().Ticks;Nonce=$nonce}
        Copy-Item (Join-Path $root 'FileFluss.Updater.exe') $txn
        if($scenario -eq 'tampered'){Add-Content (Join-Path $next 'FileFluss.Core.dll') 'tampered'}
        $helper=Start-Process -FilePath (Join-Path $txn 'FileFluss.Updater.exe') -ArgumentList '--apply' -WorkingDirectory $txn -RedirectStandardOutput (Join-Path $Evidence "$scenario-stdout.txt") -RedirectStandardError (Join-Path $Evidence "$scenario-stderr.txt") -PassThru
        $status=Join-Path $txn 'status.json'
        try{
            $timer=[Diagnostics.Stopwatch]::StartNew()
            while((State $status) -ne 'armed' -and -not $helper.HasExited -and $timer.Elapsed.TotalSeconds -lt 30){Start-Sleep -Milliseconds 100}
            if($scenario -ne 'tampered'){
                if((State $status) -ne 'armed'){throw "Updater did not arm: $scenario"}
                if($old.HasExited){throw 'Fixture exited before permission.'}
                if((Get-Content (Join-Path $root 'FileFluss.portable.json') -Raw|ConvertFrom-Json).version -ne '1.0.0-rc.7'){throw 'Replaced live installation.'}
            }
            if($scenario -in @('success','rollback')){[IO.File]::WriteAllText((Join-Path $txn 'proceed.txt'),$nonce,$utf8)}
            [IO.File]::WriteAllText($stop,'normal exit',$utf8)
            if(-not $old.WaitForExit(15000)){throw 'Old fixture did not exit normally.'}
            if(-not $helper.WaitForExit(90000)){throw 'Updater failed to exit.'}
            $expected=if($scenario -eq 'success'){'1.0.0-rc.8'}else{'1.0.0-rc.7'}
            $actual=(Get-Content (Join-Path $root 'FileFluss.portable.json') -Raw|ConvertFrom-Json).version
            $expectedState=switch($scenario){'success'{'healthy'}'rollback'{'rolled-back'}default{'error'}}
            if($actual -ne $expected -or (State $status) -ne $expectedState){throw "Unexpected result: $scenario, $actual, $(State $status)"}
            if($scenario -eq 'success' -and -not (Test-Path (Join-Path $txn 'previous\FileFluss.exe'))){throw 'Missing retained previous package.'}
            if((Get-Content -Raw $profile) -ne '{"settings":"retained outside the installation"}'){throw 'External settings changed.'}
            $results+=@{scenario=$scenario;state=$expectedState;version=$actual;exitCode=$helper.ExitCode;pass=$true}
            Copy-Item $status (Join-Path $Evidence "$scenario-status.json")
            $results|ConvertTo-Json|Set-Content (Join-Path $Evidence 'results.json')
            Write-Host "PASS portable updater $scenario"
        }finally{
            if(-not $old.HasExited){[IO.File]::WriteAllText($stop,'normal exit',$utf8);[void]$old.WaitForExit(15000)}
        }
    }
}finally{$key.Dispose()}
