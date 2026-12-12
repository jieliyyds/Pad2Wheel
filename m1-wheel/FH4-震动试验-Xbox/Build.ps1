param([string]$DotNet = 'dotnet')

$ErrorActionPreference = 'Stop'
$dotnetExe = (Get-Command $DotNet -CommandType Application | Select-Object -First 1).Source
$sdk = (& $dotnetExe --list-sdks) | Where-Object { $_ -match '^10\.' } | Select-Object -Last 1
if ($sdk -notmatch '^(\S+) \[(.+)\]$') {
    throw 'The .NET 10 x64 SDK is required. Provide its dotnet.exe path via -DotNet.'
}

$compiler = Join-Path (Join-Path $Matches[2] $Matches[1]) 'Roslyn\bincore\csc.dll'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$references = @('mscorlib.dll', 'System.dll', 'System.Core.dll') | ForEach-Object {
    '/reference:' + (Join-Path $framework $_)
}
$source = @('Trial.cs', 'TrialTests.cs', 'TargetPad.cs', '..\FH4-隔离检查\ControllerCheck.cs',
    '..\FH4-隔离检查\GripPulse.cs', '..\修正版-1.0.3\src\Controller.cs') | ForEach-Object {
    Join-Path $PSScriptRoot $_
}
$bin = Join-Path $PSScriptRoot 'bin'
[void](New-Item -ItemType Directory -Force -Path $bin)
$exe = Join-Path $bin '地平线4握把震动试验.exe'
& $dotnetExe $compiler /nologo /target:exe /platform:x64 /optimize+ /noconfig /nostdlib+ /warnaserror+ /codepage:65001 /main:Program "/out:$exe" @references @source
exit $LASTEXITCODE
