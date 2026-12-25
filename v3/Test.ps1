#requires -Version 7.4
param(
    [switch]$Native,
    [string]$PackageDirectory = "$PSScriptRoot/artifacts/FOG-Prime-3.0.0"
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $bin = 'Tests/bin/Release/net10.0-windows'
    $run = "artifacts/check-$([guid]::NewGuid().ToString('N'))"
    $dll = "$bin/FOG.Agent.Tests.dll"
    if (!$Native) {
        dotnet build Tests -c Release -clp:ErrorsOnly
        if ($LASTEXITCODE) { throw 'Test build failed.' }
        foreach ($suite in 'adaptive','home47','desktop-home','desktop-deep','dock') {
            dotnet $dll $suite "$run/$suite"
            if ($LASTEXITCODE) { throw "Failed: $suite" }
        }
        return
    }

    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Native checks require an elevated terminal on an isolated test PC.'
    }
    . "$PSScriptRoot/Release.ps1"
    $package = (Resolve-Path -LiteralPath $PackageDirectory).Path
    Assert-ReleaseTree $package
    $app = "$package/app"
    $engine = "$app/runtime/FOG.Engine.exe"
    $agent = "$app/FOG.Agent.exe"
    $dest = "$run/qa/startup-stand"
    if (!(Test-Path $dll)) { throw 'Run the managed tests first.' }
    New-Item $dest -ItemType Directory | Out-Null
    Copy-Item "$bin/*" $dest -Recurse
    Copy-Item "$app/runtime","$app/runtime.manifest.json" $dest -Recurse
    foreach ($suite in 'profiles','startup481') {
        dotnet "$dest/FOG.Agent.Tests.dll" $suite $dest
        if ($LASTEXITCODE) { throw "Failed or skipped: $suite" }
    }
    # Explicit fixture entry points only. Never fall through to normal startup.
    function Run-Fixture([string]$File, [string[]]$Arguments, [string]$Expected) {
        $info = [Diagnostics.ProcessStartInfo]::new($File)
        $info.WorkingDirectory = Split-Path $File
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
        $proc = [Diagnostics.Process]::Start($info)
        try {
            $stdout = $proc.StandardOutput.ReadToEndAsync()
            $stderr = $proc.StandardError.ReadToEndAsync()
            if (!$proc.WaitForExit(30000)) {
                $proc.Kill($true)
                throw "Timed out: $($Arguments[0])"
            }
            $result = $stdout.GetAwaiter().GetResult()
            $errors = $stderr.GetAwaiter().GetResult()
            if ($proc.ExitCode -ne 0 -or $result -notmatch $Expected) {
                throw "Failed $($Arguments[0]) ($($proc.ExitCode)): $result $errors"
            }
            $result.Trim()
        } finally { $proc.Dispose() }
    }
    Run-Fixture $engine @('--fog-targeted-path-check') 'PASS: [1-9][0-9]* checks in real TCP selection/replay path'
    Run-Fixture $agent @('--verify-engine-control', $engine) 'stale rejection, rollback, commit, revoke'
    Run-Fixture $agent @('--verify-experimental-transport', $engine) 'rollback, commit, topology revoke'
    Assert-ReleaseTree $package
    "PASS: packaged Agent and Engine; driver-free fixtures only."
} finally {
    Pop-Location
}
