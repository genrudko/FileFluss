# Build and stage the native network libraries for a Windows publish.
# CMake and Visual Studio C++ tools for the target architecture are required.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('x64','arm64')] [string] $Arch,
    [Parameter(Mandatory)] [string] $Destination
)
$ErrorActionPreference = 'Stop'
$windows = Split-Path -Parent $PSScriptRoot
$root = Join-Path $windows 'artifacts\network-build'
$Destination = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Force $root,$Destination | Out-Null
function Invoke-Checked([string] $File, [string[]] $Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File exited with $LASTEXITCODE" }
}
function Get-PinnedArchive([string] $Name, [string] $Url, [string] $Hash) {
    $file = Join-Path $root $Name
    if (-not (Test-Path $file)) {
        $temp = "$file.download"
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $temp
        if ((Get-FileHash $temp -Algorithm SHA256).Hash -ne $Hash) {
            Remove-Item $temp -Force
            throw "Source archive checksum mismatch: $Name"
        }
        Move-Item $temp $file
    }
    if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $Hash) {
        throw "Source archive checksum mismatch: $Name"
    }
    return $file
}
$nfsCommit = '18c5c73ee88bb7dc8da0d55dc95164bb77e49dc6'
$smbCommit = '582635541d2ec0c84eac5f66cbebd41e2d35c7ae'
$nfsArchive = Get-PinnedArchive 'libnfs-6.0.2.tar.gz' "https://codeload.github.com/sahlberg/libnfs/tar.gz/$nfsCommit" 'e38f88ae024a7dccd3a7c453915f6edbdf6fd4fdacee19f67bb61388d54eb5f3'
$smbArchive = Get-PinnedArchive 'SMBLibrary-1.5.8.1.tar.gz' "https://codeload.github.com/TalAloni/SMBLibrary/tar.gz/$smbCommit" '8dd14ade2308e81435bdbc0f2239e78dcffccb9333d25e27a193066802303460'
# Separate extraction/build directories per architecture; never reuse an old native DLL.
$work = Join-Path $root $Arch
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work | Out-Null
Invoke-Checked tar.exe @('-xzf', $nfsArchive, '-C', $work)
Invoke-Checked tar.exe @('-xzf', $smbArchive, '-C', $work)
$source = Join-Path $work "libnfs-$nfsCommit"
$build = Join-Path $work 'build'
$install = Join-Path $work 'install'
$platform = if ($Arch -eq 'arm64') { 'ARM64' } else { 'x64' }
Invoke-Checked cmake @('-S', (Join-Path $windows 'ThirdParty\NfsShim'), '-B', $build,
    '-G', 'Visual Studio 17 2022', '-A', $platform,
    "-DLIBNFS_SOURCE_DIR=$source", "-DCMAKE_INSTALL_PREFIX=$install",
    '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded')
Invoke-Checked cmake @('--build', $build, '--config', 'Release', '--parallel')
Invoke-Checked cmake @('--install', $build, '--config', 'Release')
foreach ($dll in @('libnfs.dll','filefluss_nfs.dll')) {
    $path = Join-Path $install "bin\$dll"
    if (-not (Test-Path $path -PathType Leaf)) { throw "Missing $dll ($Arch)" }
    Copy-Item $path $Destination -Force
}
$thirdParty = Join-Path $Destination 'ThirdParty'
New-Item -ItemType Directory -Force $thirdParty | Out-Null
Copy-Item $nfsArchive,$smbArchive $thirdParty -Force
Copy-Item (Join-Path $source 'COPYING') (Join-Path $thirdParty 'libnfs-COPYING.txt') -Force
Copy-Item (Join-Path $source 'LICENCE-LGPL-2.1.txt') (Join-Path $thirdParty 'libnfs-LGPL-2.1.txt') -Force
Copy-Item (Join-Path $work "SMBLibrary-$smbCommit\License.txt") (Join-Path $thirdParty 'SMBLibrary-LICENSE.txt') -Force
Copy-Item (Join-Path $windows 'ThirdParty\NETWORK-NOTICES.txt') $thirdParty -Force
Copy-Item (Join-Path $windows 'ThirdParty\NfsShim') $thirdParty -Recurse -Force
Copy-Item (Join-Path (Split-Path -Parent $windows) 'LICENSE') (Join-Path $Destination 'LICENSE.txt') -Force
Write-Host "Staged $Arch network libraries and corresponding third-party sources."
