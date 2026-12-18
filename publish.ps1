# Builds release zips for the editor and the updater.
#   release/SSQE<version>.zip, release/SSQE<version>-linux.zip  -> attach to the GitHub release named <version>
#   SSQE Updater.zip, SSQE Updater-linux.zip, updater_version     -> commit to master (the editor downloads them from there)
# Requires the .NET 8 SDK. Run from anywhere: powershell -File publish.ps1

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$root = $PSScriptRoot
$editor = Join-Path $root 'Editor\New SSQE\New SSQE.csproj'
$updater = Join-Path $root 'Updater\SSQE Updater\SSQE Updater.csproj'
$out = Join-Path $root 'release'
$work = Join-Path $out 'work'

function Get-AssemblyVersion([string]$file) {
    $match = Select-String -Path $file -Pattern 'AssemblyFileVersion\("([^"]+)"\)'
    return $match.Matches[0].Groups[1].Value
}

# Zips the given files flat; Linux binaries get the executable bit so they run after extraction
function New-Zip([string]$zip, [string[]]$files, [bool]$executable) {
    if (Test-Path $zip) { Remove-Item $zip }
    $archive = [System.IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in $files) {
            $entry = [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, (Split-Path $file -Leaf), 'Optimal')
            if ($executable) { $entry.ExternalAttributes = [Convert]::ToInt32('100755', 8) -shl 16 }
        }
    }
    finally { $archive.Dispose() }
}

function Publish([string]$project, [string]$rid, [string]$dir) {
    dotnet publish $project -c Release -r $rid -o $dir --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project ($rid)" }
}

$version = Get-AssemblyVersion (Join-Path $root 'Editor\New SSQE\Properties\AssemblyInfo.cs')
$updaterVersion = Get-AssemblyVersion (Join-Path $root 'Updater\SSQE Updater\Properties\AssemblyInfo.cs')

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null

foreach ($target in @(@{ Rid = 'win-x64'; Suffix = ''; Ext = '.exe' }, @{ Rid = 'linux-x64'; Suffix = '-linux'; Ext = '' })) {
    $linux = $target.Rid -like 'linux*'

    $dir = Join-Path $work "editor-$($target.Rid)"
    Publish $editor $target.Rid $dir
    New-Zip (Join-Path $out "SSQE$version$($target.Suffix).zip") @(Join-Path $dir "Sound Space Quantum Editor$($target.Ext)") $linux

    $dir = Join-Path $work "updater-$($target.Rid)"
    Publish $updater $target.Rid $dir
    New-Zip (Join-Path $root "SSQE Updater$($target.Suffix).zip") @(Join-Path $dir "SSQE Updater$($target.Ext)") $linux
}

Set-Content -Path (Join-Path $root 'updater_version') -Value $updaterVersion -NoNewline
Remove-Item $work -Recurse -Force

Write-Host "Editor $version -> $out"
Write-Host "Updater $updaterVersion -> SSQE Updater.zip, SSQE Updater-linux.zip, updater_version"
