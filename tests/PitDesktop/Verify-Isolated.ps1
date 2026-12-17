[CmdletBinding()]
param([switch]$IsolatedDesktop)
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or -not [Environment]::Is64BitOperatingSystem) { throw 'Requires Windows x64.' }
if (-not $IsolatedDesktop -or -not [Environment]::UserInteractive) {
    throw 'Opt in only on a dedicated, unlocked Windows test desktop. This test moves the real cursor.'
}
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$results = Join-Path $root ('artifacts\pit-test-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $results)
Write-Host "Artifacts: $results"
& powershell.exe -NoProfile -File "$root\desktop-v1\Service\Build.ps1"
if ($LASTEXITCODE -ne 0) { throw 'Service build failed.' }
& dotnet build "$PSScriptRoot\PitDesktop.csproj" -c Release -r win-x64 --self-contained false
if ($LASTEXITCODE -ne 0) { throw 'Desktop fixture build failed.' }
$app = "$root\desktop-v1\bin\Release\net10.0-windows\win-x64"
$test = "$PSScriptRoot\bin\Release\net10.0-windows\win-x64"
$exe = Join-Path $app 'Pad2Wheel.exe'
$dll = Join-Path $app 'Pad2Wheel.dll'
$sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $dll).Hash
if ((Get-FileHash -Algorithm SHA256 -LiteralPath "$test\Pad2Wheel.dll").Hash -ne $sha) { throw 'Wrong assembly.' }
$sha | Set-Content -Encoding ASCII -LiteralPath "$results\assembly.sha256"
$preview = Start-Process -FilePath $exe -ArgumentList '--pit-preview', ('"' + $results + '"') -PassThru
if (-not $preview.WaitForExit(120000)) { throw 'Preview timed out; inspect the isolated desktop.' }
if ($preview.ExitCode -ne 0 -or @(Get-ChildItem "$results\PIT-*\PASS.txt").Count -ne 1) { throw 'Pad2Wheel.exe --pit-preview did not pass.' }
$old = $env:P2W_ISOLATED_DESKTOP
try {
    $env:P2W_ISOLATED_DESKTOP = '1'
    & "$test\PitDesktop.exe" '--isolated-desktop' $results $dll
    if ($LASTEXITCODE -ne 0 -or @(Get-ChildItem "$results\pointer-*\PASS.txt").Count -ne 1) { throw 'Native pointer test did not pass.' }
} finally {
    $env:P2W_ISOLATED_DESKTOP = $old
}
Write-Host "PASS for this desktop. Review PNGs manually. Other DPI settings and hardware are not implied."
