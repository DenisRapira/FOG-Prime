#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$source = (Resolve-Path -LiteralPath $ReleaseDirectory).Path
$out = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if (Test-Path -LiteralPath $out) { throw 'Choose a new release directory.' }
. "$root/v3/Release.ps1"
$windows = 'FOG-Prime-v3.0.0-win-x64.zip'
$archive = 'FOG-Prime-v3.0.0-source.zip'
$prefix = 'FOG-Prime-v3.0.0-source/'
$deps = @{
    'cygwin-3.4.10-1-src.tar.xz' = 'AC70AF0D4E644732F74946F55F7BAFE010BAB9B9DA39A9327C3F0367F1FA43A2'
    'WinDivert-2.2.2-source.tar.gz' = 'B26A67DD9F58A899DB1AA5B47A467C0EFB98CF0D6CF357EC46C1198C260CCD7F'
}
$stage = Join-Path (Split-Path $out) ('.source-' + [guid]::NewGuid().ToString('N'))
$temp = [IO.Directory]::CreateTempSubdirectory('FOG-source-')
try {
    $paths = 'v3','docs/RELEASE-3.0.0.md','build/prepare-v3-source.ps1'
    $changes = git -C $root status --porcelain -- $paths
    if ($LASTEXITCODE -or $changes) { throw 'Commit the reviewed source files before exporting.' }
    $revision = git -C $root rev-parse HEAD
    if ($LASTEXITCODE) { throw 'Cannot resolve source revision.' }
    New-Item $stage -ItemType Directory | Out-Null
    Copy-BuildInputs "$temp/inputs" "$source/$windows"
    git -C $root archive --format=zip "--prefix=$prefix" -o "$stage/$archive" $revision -- $paths
    if ($LASTEXITCODE) { throw 'Source export failed.' }
    $zip = [IO.Compression.ZipFile]::Open("$stage/$archive", 'Update')
    try {
        $stamp = $zip.GetEntry("${prefix}v3/Build.ps1").LastWriteTime
        function Add-Entry($path, $name) {
            $entry = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $path, "$prefix$name", 'Optimal')
            $entry.LastWriteTime = $stamp
        }
        foreach ($file in $inputsNeeded) { Add-Entry "$temp/inputs/$file" "v3/inputs/$file" }
        foreach ($file in ($deps.Keys | Sort-Object)) {
            if ((Get-FileHash "$source/$file").Hash -ne $deps[$file]) { throw "Dependency source mismatch: $file" }
            Add-Entry "$source/$file" "dependencies/$file"
        }
        if ($zip.Entries | Where-Object { $_.FullName -match '(?i)\.exe$|/(bin|obj|qa|artifacts|\.git)/|\.(pfx|p12|key|log)$' }) {
            throw 'Unexpected source bundle entry.'
        }
    } finally { $zip.Dispose() }
    Copy-Item "$source/$windows" $stage
    $sums = foreach ($name in $windows,$archive) {
        $hash = (Get-FileHash "$stage/$name").Hash.ToLowerInvariant()
        if ($name -eq $windows -and $hash -ne 'ec428863ae3ec2a110baaee8166a3c53596e5b3f3757f4aba855fda4ce962428') {
            throw 'Windows archive changed during export.'
        }
        "$hash  $name"
    }
    $sums | Set-Content "$stage/SHA256SUMS.txt" -Encoding ascii
    [IO.Directory]::Move($stage, $out)
    "Exported $revision to $out"
    $sums
} finally {
    $temp.Delete($true)
    if (Test-Path -LiteralPath $stage) { [IO.Directory]::Delete($stage, $true) }
}
