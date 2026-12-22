# Shared production/qualification inventory writer. No private signing keys
# are part of the archive or needed by Windows CI.
param(
    [Parameter(Mandatory)][string]$Folder,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-(alpha|beta|rc)\.\d+)?$')][string]$Version,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path $Folder).Path.TrimEnd('\')+'\'
$marker=Join-Path $root 'FileFluss.portable.json'
if(Test-Path -LiteralPath $marker){throw 'Portable inventory already exists.'}
$files=@(Get-ChildItem -LiteralPath $root -Recurse -File | Sort-Object FullName | ForEach-Object {
    if($_.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked file in portable package.'}
    [ordered]@{
        path=$_.FullName.Substring($root.Length).Replace('\','/')
        bytes=[long]$_.Length
        sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})
$inventory=[ordered]@{format=1;product='FileFluss.Windows.Portable';version=$Version;architecture=$Architecture;files=$files}
[IO.File]::WriteAllText($marker,($inventory|ConvertTo-Json -Depth 6 -Compress),[Text.UTF8Encoding]::new($false))
