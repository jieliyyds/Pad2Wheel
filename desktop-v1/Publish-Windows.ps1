param([switch]$WithMatrix, [ValidatePattern('^[0-9][0-9A-Za-z.+-]{1,95}$')][string]$PrivateInformationalVersion)
$ErrorActionPreference = 'Stop'
# Windows x64; no elevation, driver installers, config files or user-data directories.
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or -not [Environment]::Is64BitOperatingSystem) { throw 'Requires Windows x64.' }
$repo = Split-Path -Parent $PSScriptRoot
$id = 'Pad2Wheel-G7-V2-internal-win-x64-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$out = Join-Path (Join-Path $repo 'artifacts') $id
if ((Test-Path -LiteralPath $out) -or (Test-Path -LiteralPath ($out + '.zip'))) { throw 'Output already exists.' }
& (Join-Path $PSScriptRoot 'Service\Build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Motion service build failed.' }
$versionArgs = @()
if ($PrivateInformationalVersion) {
    $versionArgs += "-p:InformationalVersion=$PrivateInformationalVersion"
    $versionArgs += '-p:IncludeSourceRevisionInInformationalVersion=false'
}
& dotnet publish (Join-Path $PSScriptRoot 'G7Pro.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $out @versionArgs
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
foreach ($name in 'Pad2Wheel.exe','G7Pro.Motion.exe','Pad2Wheel.dll','Pad2Wheel.deps.json','Pad2Wheel.runtimeconfig.json','QRCoder.dll','coreclr.dll','PresentationFramework.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $out $name) -PathType Leaf)) { throw "Missing file: $name" }
}
$notices = Join-Path $out 'Notices'
[void](New-Item -ItemType Directory -Path $notices)
Copy-Item -LiteralPath (Join-Path $repo 'docs\QRCoder-LICENSE.txt') -Destination $notices
$assets = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'obj\project.assets.json') | ConvertFrom-Json
$deps = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $out 'Pad2Wheel.deps.json') | ConvertFrom-Json
$packs = @($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'runtimepack.*' })
if ($packs.Count -lt 3) { throw 'Cannot identify runtime packs.' }
foreach ($pack in $packs) {
    $parts = $pack.Substring('runtimepack.'.Length).Split('/')
    $found = $false
    foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
        $path = Join-Path (Join-Path $folder $parts[0].ToLowerInvariant()) $parts[1]
        if (-not (Test-Path -LiteralPath $path)) { continue }
        foreach ($doc in Get-ChildItem -LiteralPath $path -File) {
            if ($doc.Name -match '^(LICENSE(\.TXT)?|THIRD-PARTY-NOTICES\.TXT)$') {
                Copy-Item -LiteralPath $doc.FullName -Destination (Join-Path $notices ($parts[0] + '-' + $doc.Name))
                if ($doc.Name -like 'LICENSE*') { $found = $true }
            }
        }
        if ($found) { break }
    }
    if (-not $found) { throw "Missing package notice: $pack" }
}
Copy-Item -LiteralPath (Join-Path $repo 'docs\WINDOWS-SETUP.md') -Destination $out
Copy-Item -LiteralPath (Join-Path $repo 'docs\G7-V2-INTERNAL.md') -Destination $out
Set-Content -LiteralPath (Join-Path $out 'Try-First-Run.cmd') -Encoding ASCII -Value '@echo off','start "" "%~dp0Pad2Wheel.exe" --try-first-run'
if ($WithMatrix) {
    $matrix = Join-Path $out 'Matrix'
    & dotnet publish (Join-Path $repo 'tools\MatrixBridge\MatrixBridge.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $matrix
    if ($LASTEXITCODE -ne 0) { throw 'Matrix adapter publish failed.' }
    if (-not (Test-Path -LiteralPath (Join-Path $matrix 'Pad2Wheel.Matrix.exe') -PathType Leaf)) { throw 'Missing Matrix adapter.' }
    Copy-Item -LiteralPath (Join-Path $repo 'tools\MatrixBridge\Start-Matrix.cmd') -Destination $out
    Copy-Item -LiteralPath (Join-Path $repo 'docs\MATRIX-PREVIEW.md') -Destination $out
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = $out + '.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($out,$zip)
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
Set-Content -LiteralPath ($zip + '.sha256') -Encoding ASCII -Value ($hash + '  ' + [IO.Path]::GetFileName($zip))
Write-Host $zip
Write-Host "SHA256 $hash"
