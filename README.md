# Pad2Wheel

Pad2Wheel 用 GameSir G7 Pro 手柄自带的体感模拟最高 900° 的方向盘。它通过 vJoy 输出转向、油门、刹车和常用按键，适用于 Windows 11 x64 和 G7 Pro 的 2.4 GHz 无线接收器。

V1.1 针对 Steam 版《极限竞速：地平线 4》和《欧洲卡车模拟 2》提供配置备份、导入和恢复。可按游戏启用已安装的 HidHide，避免实体手柄与虚拟方向盘同时输入。

## 从源码构建

需要 Windows 11 x64、PowerShell 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。在仓库根目录运行：

```powershell
powershell -NoProfile -File .\desktop-v1\Service\Build.ps1
dotnet build .\desktop-v1\G7Pro.csproj -c Release
```

构建完成后，打开 `desktop-v1\bin\Release\net10.0-windows\G7Pro.exe`。游戏输出需要已安装的 [vJoy 2.2.2.0](https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0)。在软件里启动体感时，Windows 会提示允许启动临时服务。完成 60° 校准和回中后，切到所选游戏即可试跑。试完从软件内点「安全停止并退出」。

## 本机自测

```powershell
$checkDir = Join-Path ([IO.Path]::GetTempPath()) ('Pad2Wheel-check-' + [guid]::NewGuid().ToString('N'))
$check = Start-Process -FilePath .\desktop-v1\bin\Release\net10.0-windows\G7Pro.exe -ArgumentList ('--verify "' + $checkDir + '"') -PassThru -Wait -WindowStyle Hidden
Get-Content -LiteralPath (Join-Path $checkDir '本机验收.txt') -Encoding UTF8
if ($check.ExitCode -ne 0) { throw 'Pad2Wheel 自测失败' }
```

本机自测覆盖校准、断流保护、退出顺序、隔离规则模拟和界面渲染。V1.1 的真实防抢、欧卡键位与断流恢复仍待游戏机复测。
