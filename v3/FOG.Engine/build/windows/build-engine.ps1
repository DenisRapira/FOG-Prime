#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$CygwinRoot,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$bin = (Resolve-Path -LiteralPath "$CygwinRoot/bin").Path
$output = Join-Path $OutputDirectory 'FOG.Engine.exe'
if (Test-Path -LiteralPath $output) { throw 'Refusing to overwrite an Engine.' }
$temp = [IO.Directory]::CreateTempSubdirectory('FOG-native-')
try {
    # Never link stale build products or write intermediates into the checkout.
    foreach ($subdir in 'upstream/nfq','targeted-recovery','build/windows') {
        $target = Join-Path $temp.FullName $subdir
        [void][IO.Directory]::CreateDirectory($target)
        Copy-Item "$root/$subdir/*" -Destination $target -Recurse
    }
    $source = Join-Path $temp.FullName 'upstream/nfq'
    $folder = & "$bin/cygpath.exe" -u -- $source
    if ($LASTEXITCODE -or !$folder -or @($folder).Count -ne 1) { throw 'Cannot resolve Cygwin path.' }
    $cmd = 'set -euo pipefail; export PATH=/usr/bin:/bin LC_ALL=C; cd -- "$1"; make -s -B -j3 -f Makefile -f ../../build/windows/release.mk release-cygwin check-native'
    & "$bin/bash.exe" --noprofile --norc -c $cmd fog-release $folder
    if ($LASTEXITCODE) { throw 'Native compile or offline unit tests failed.' }
    $hash = (Get-FileHash "$source/winws.exe").Hash
    $manifest = Get-Content "$root/../FOG.Agent/FOG.Agent.TrustedRuntimeManifest.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($hash -ne $manifest.sha256['FOG.Engine.exe']) { throw "Engine mismatch: $hash. Check compiler and libraries." }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory, $PWD.Path))
    [IO.File]::Copy("$source/winws.exe", [IO.Path]::GetFullPath($output, $PWD.Path), $false)
    "Verified native Engine: $hash"
} finally {
    $temp.Delete($true)
}
