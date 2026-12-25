#requires -Version 7.4
param(
    [string]$CygwinRoot = $env:CYGWIN_ROOT,
    [string]$RuntimeArchive,
    [string]$OutputDirectory = "$PSScriptRoot/artifacts/FOG-Prime-3.0.0"
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Windows x64 is required.' }
if (!$CygwinRoot) { throw 'Set -CygwinRoot to the Cygwin installation directory.' }
if (!$RuntimeArchive -and !(Test-Path "$PSScriptRoot/inputs")) {
    throw 'Use the full source bundle or provide -RuntimeArchive pointing to the Windows ZIP.'
}
. "$PSScriptRoot/Release.ps1"
$outputPath = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if (Test-Path -LiteralPath $outputPath) { throw 'Choose a new output directory.' }
$parent = Split-Path $outputPath
[void][IO.Directory]::CreateDirectory($parent)
$temp = [IO.Directory]::CreateTempSubdirectory('FOG-build-')
$stage = Join-Path $parent ('.fog-' + [guid]::NewGuid().ToString('N'))
function Publish($project) {
    dotnet publish "$PSScriptRoot/$project" -r win-x64 -c Release --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o "$temp/$project" -clp:ErrorsOnly
    if ($LASTEXITCODE) { throw "Publish failed: $project" }
}
try {
    New-Item $stage -ItemType Directory | Out-Null
    Copy-BuildInputs $stage $RuntimeArchive
    foreach ($key in $resources.Keys) {
        Copy-Item -LiteralPath "$PSScriptRoot/$($resources[$key])" -Destination "$stage/$key"
        Assert-ReleaseFile "$stage/$key" $key
    }
    & "$PSScriptRoot/FOG.Engine/build/windows/build-engine.ps1" -CygwinRoot $CygwinRoot -OutputDirectory "$stage/app/runtime"
    Assert-ReleaseFile "$stage/app/runtime/FOG.Engine.exe" 'app/runtime/FOG.Engine.exe'
    Publish 'FOG.Agent'
    $agent = "$temp/FOG.Agent/FOG.Agent.exe"
    Assert-ReleaseFile $agent 'app/FOG.Agent.exe'
    if ((Get-FileHash $agent).Hash -ne (Get-Content "$PSScriptRoot/UI/FOG.WebView2.TrustedAgent.sha256" -Raw).Trim()) {
        throw 'Agent does not match the UI binding.'
    }
    Publish 'UI'
    Copy-Item $agent "$stage/app/"
    Copy-Item "$temp/UI/FOG Prime.exe" $stage
    Copy-Item $releaseManifest "$stage/app/build-info.json"
    Assert-ReleaseTree $stage
    [IO.Directory]::Move($stage, $outputPath)
    "Verified $($release.files.Count + 1) files including all three rebuilt executables: $outputPath"
} finally {
    $temp.Delete($true)
    if (Test-Path -LiteralPath $stage) { [IO.Directory]::Delete($stage, $true) }
}
