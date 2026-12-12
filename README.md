# Pad2Wheel

Pad2Wheel 用 GameSir G7 Pro 自带体感模拟最高 900° 的方向盘。Windows 11 x64 上通过 vJoy 输出转向、油门、刹车和常用按键，主要测试 G7 Pro 的 2.4 GHz 无线接收器。

V1.3.1 支持为 Steam 版《极限竞速：地平线 4》和《欧洲卡车模拟 2》导入、备份和还原键位，也可自定义游戏和按游戏开启防抢输入。换电脑继续开发时，先看[回测基线和验收清单](docs/HANDOFF.md)。

## 从源码构建

需要 Windows 11 x64、PowerShell 和 [.NET 10 x64 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。在仓库根目录运行：

```powershell
powershell -NoProfile -File .\desktop-v1\Service\Build.ps1
dotnet build .\desktop-v1\G7Pro.csproj -c Release
```

构建完成后，打开 `desktop-v1\bin\Release\net10.0-windows\G7Pro.exe`。上面的构建命令生成开发版。需要把运行库一起打进测试目录时，先构建体感服务，再运行：

```powershell
dotnet publish .\desktop-v1\G7Pro.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\Pad2Wheel
```

游戏输出需独立安装 [vJoy 2.2.2.0](https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0)。如需防抢，再装官方 [HidHide](https://github.com/nefarius/HidHide/releases)。启动体感时，Windows 会请求授权启动临时服务。完成 60° 校准和回中，再切到已加入白名单的游戏。试完在软件内点「安全停止并退出」。

## 本机自测

```powershell
$checkDir = Join-Path ([IO.Path]::GetTempPath()) ('Pad2Wheel-check-' + [guid]::NewGuid().ToString('N'))
$check = Start-Process -FilePath .\desktop-v1\bin\Release\net10.0-windows\G7Pro.exe -ArgumentList ('--verify "' + $checkDir + '"') -PassThru -Wait -WindowStyle Hidden
Get-Content -LiteralPath (Join-Path $checkDir '本机验收.txt') -Encoding UTF8
if ($check.ExitCode -ne 0) { throw 'Pad2Wheel 自测失败' }
```

自测覆盖校准、断流保护、退出顺序、配置读写、防抢规则模拟和界面渲染。实机通过与待测项见交接清单。

[《地平线 4》Xbox 握把震动试验](m1-wheel/FH4-震动试验-Xbox/README.md)可独立构建和运行。旧版震动试验源码供回溯。

## 构建 Xbox 版握把震动试验

```powershell
powershell -NoProfile -File .\m1-wheel\FH4-震动试验-Xbox\Build.ps1
& '.\m1-wheel\FH4-震动试验-Xbox\bin\地平线4握把震动试验.exe' --self-test
```

重编输出用于开发自测。恢复实测版本时，请使用同版 ZIP 存档中的现成程序。
