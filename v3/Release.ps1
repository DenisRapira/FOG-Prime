# Only accept the original distribution inventory, including the native hashes.
$releaseManifest = Join-Path $PSScriptRoot 'release-manifest.json'
if ((Get-FileHash $releaseManifest).Hash -ne 'CEB7B4EACFC47E528798EE00698BE77E319ACF4A547027DAE9CDF6D23B3E6493') {
    throw 'Unexpected release manifest.'
}
$release = Get-Content $releaseManifest -Raw | ConvertFrom-Json -AsHashtable
$executables = 'FOG Prime.exe','app/FOG.Agent.exe','app/runtime/FOG.Engine.exe'
$resources = @{
    'app/profiles.json' = 'FOG.Agent/FOG.Agent.TrustedProfiles.json'
    'app/runtime.manifest.json' = 'FOG.Agent/FOG.Agent.TrustedRuntimeManifest.json'
}
$inputsNeeded = $release.files.Keys | Where-Object { $_ -notin $executables -and !$resources.ContainsKey($_) }

function Assert-ReleaseFile([string]$Path, [string]$Key) {
    if (!$release.files.Contains($Key) -or (Get-FileHash -LiteralPath $Path).Hash -ne $release.files[$Key]) {
        throw "Release mismatch: $Key"
    }
}

function Assert-ReleaseTree([string]$Directory) {
    $items = @(Get-ChildItem -LiteralPath $Directory -Recurse -Force)
    if ($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) { throw 'Unexpected redirect in package.' }
    if (@($items | Where-Object { !$_.PSIsContainer }).Count -ne $release.files.Count + 1) { throw 'Unexpected package inventory.' }
    foreach ($key in $release.files.Keys) { Assert-ReleaseFile "$Directory/$key" $key }
    if ((Get-FileHash "$Directory/app/build-info.json").Hash -ne (Get-FileHash $releaseManifest).Hash) { throw 'Wrong build metadata.' }
}

function Copy-BuildInputs([string]$Destination, [string]$RuntimeArchive) {
    $zip = $null
    if ($RuntimeArchive) {
        if ((Get-FileHash -LiteralPath $RuntimeArchive).Hash -ne 'ec428863ae3ec2a110baaee8166a3c53596e5b3f3757f4aba855fda4ce962428') {
            throw 'Wrong v3.0.0 Windows archive.'
        }
        $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $RuntimeArchive).Path)
    }
    try {
        foreach ($key in $inputsNeeded) {
            if ($key -like '*.exe') { throw 'Executables must be built from source.' }
            $target = Join-Path $Destination $key
            [void][IO.Directory]::CreateDirectory((Split-Path $target))
            if ($zip) {
                $entry = $zip.GetEntry("FOG-Prime-3.0.0/$key")
                if (!$entry) { throw "Missing input: $key" }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target)
            } else {
                Copy-Item -LiteralPath "$PSScriptRoot/inputs/$key" -Destination $target
            }
            Assert-ReleaseFile $target $key
        }
    } finally {
        if ($zip) { $zip.Dispose() }
    }
}
