param([string]$DotNet = 'dotnet')

$ErrorActionPreference = 'Stop'

$dotnetExe = (Get-Command $DotNet -CommandType Application | Select-Object -First 1).Source
$sdk = (& $dotnetExe --list-sdks) | Where-Object { $_ -match '^10\.' } | Select-Object -Last 1
if ($sdk -notmatch '^(\S+) \[(.+)\]$') {
    throw 'The .NET 10 x64 SDK is required. Install it or provide -DotNet with its dotnet.exe path.'
}
$compiler = Join-Path (Join-Path $Matches[2] $Matches[1]) 'Roslyn\bincore\csc.dll'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$metadata = Join-Path $env:SystemRoot 'System32\WinMetadata'
$gac = Join-Path $env:SystemRoot 'Microsoft.NET\assembly\GAC_MSIL'
$bin = Join-Path $PSScriptRoot 'bin'
[void](New-Item -ItemType Directory -Force -Path $bin)

$references = @('mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Runtime.WindowsRuntime.dll') |
    ForEach-Object { Join-Path $framework $_ }
$references += @('Windows.Gaming.winmd', 'Windows.Foundation.winmd') |
    ForEach-Object { Join-Path $metadata $_ }
$references += @('System.Runtime', 'System.Runtime.InteropServices.WindowsRuntime') | ForEach-Object {
    $file = Get-ChildItem -LiteralPath (Join-Path $gac $_) -Recurse -Filter "$_.dll" |
        Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $file) { throw "Missing Windows .NET Framework assembly: $_" }
    $file.FullName
}
$referenceArgs = foreach ($reference in $references) {
    if (-not (Test-Path -LiteralPath $reference -PathType Leaf)) { throw "Missing Windows reference: $reference" }
    "/reference:$reference"
}
$source = @('Trial.cs', 'TrialTests.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$exe = Join-Path $bin '地平线4震动试验.exe'
& $dotnetExe $compiler /nologo /target:exe /platform:x64 /optimize+ /noconfig /nostdlib+ /codepage:65001 "/out:$exe" @referenceArgs @source
exit $LASTEXITCODE
