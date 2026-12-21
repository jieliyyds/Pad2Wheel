$ErrorActionPreference = 'Stop'
$baseline = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\m1-wheel\修正版-1.0.3\src')).Path
$bin = Join-Path $PSScriptRoot 'bin'
[void](New-Item -ItemType Directory -Force -Path $bin)
$install = (Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $baseline 'Install.cs')).Replace('G7ProWheelM1','G7ProWheelV1').Replace('OpenBot G7 Pro M1 owner 853C52AF','OpenBot G7 Pro V1 owner 2D90F0C1').Replace('G7ProWheel.exe','G7Pro.Motion.exe')
$installPath = Join-Path $bin 'V1Install.cs'
Set-Content -Encoding UTF8 -LiteralPath $installPath -Value $install
$files = @('Controller.cs','MotionStream.cs','Report.cs','Target.cs','TargetIdentity.cs','WheelMath.cs') | ForEach-Object { Join-Path $baseline $_ }
$files += @('Gip.cs','Worker.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path $bin 'G7Pro.Motion.exe'
& $csc /nologo /unsafe+ /utf8output /warnaserror+ /optimize+ /target:exe /platform:x64 /codepage:65001 /reference:System.Management.dll /reference:System.ServiceProcess.dll "/out:$exe" (Join-Path $PSScriptRoot 'Entry.cs') $installPath @files
exit $LASTEXITCODE
