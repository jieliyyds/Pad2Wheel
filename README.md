# Pad2Wheel

**把手柄、手机和自制外设，组合成一只 Windows 虚拟方向盘。**

可以只用 GameSir G7 Pro，转动手柄控制方向，扳机控制油刹。也可以把手机固定在转盘中央，让手机负责转向和仪表，手柄继续管油刹与按键。接上独立踏板后只换油刹来源。不用手柄时，取消 XInput 按键和 LT/RT 辅助分配即可。

*Mix phone motion, gamepad controls and DIY inputs into one virtual racing wheel on Windows via vJoy.*

[Windows 初次使用与配置恢复](docs/WINDOWS-SETUP.md) · [手机配对与排障](docs/STAGE1-PHONE.md) · [外设接入与示例](docs/INPUT-PROVIDERS.md) · [握把反馈](docs/GRIP.md) · [Matrix 开发板（可选 USB／蓝牙输入）](docs/MATRIX-PREVIEW.md)

## 第一次使用

**「设备与通道」决定谁负责什么，「通用体感底座」负责连接、校准和回中。** 设备分配跨游戏共用；每款游戏可单独设置转向范围（360° / 540° / 720° / 900°）、死区、曲线和前台白名单。

### 1. 准备 Windows 电脑

若已有可信的自包含包，完整解压后运行 Pad2Wheel.exe，按首次指引只读检查驱动，不需要 SDK。以下 SDK 和构建命令只针对源码用户。

- Windows 11 x64、PowerShell 和 [.NET 10 x64 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。首次构建需联网还原 NuGet 依赖。
- 单独安装 [vJoy 2.2.2.0](https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0)，驱动和接口 DLL 要同版。启用**设备 1**，勾选 X、Y、Z 三轴，按钮建议设为 16 个（至少 14 个）。
- [HidHide](https://github.com/nefarius/HidHide/releases) 仅在需要防止实体手柄与虚拟方向盘同时抢输入时使用，不是启动前提。换目录后检查程序路径是否仍获准读取手柄。

### 2. 从源码编译并启动

下载并完整解压源码，或克隆仓库。退出旧版，在含有本文件的仓库根目录打开 PowerShell。先编译配套体感服务，再编译主程序：

```powershell
powershell -NoProfile -File .\desktop-v1\Service\Build.ps1
if ($LASTEXITCODE -ne 0) { throw '体感服务编译失败' }
dotnet build .\desktop-v1\G7Pro.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw '主程序编译失败' }
Start-Process .\desktop-v1\bin\Release\net10.0-windows\Pad2Wheel.exe
```

入口已改为 **Pad2Wheel.exe**；原配置目录保持 %LOCALAPPDATA%\\OpenBot\\G7ProWheel\\V1，G7 Pro 专用体感服务仍叫 G7Pro.Motion.exe。请先安全退出旧版，将新包完整解压到新目录，勿手动重命名或只拷单个 EXE。更新旧快捷方式、启动项以及 HidHide Applications 里的新完整程序路径；确认新路径能用后，再按需移除旧路径。先备份配置，旧版可能不认识更新后的外设分配。

### 3. 选择一种开法

[设备与通道：按用途编辑、已登记设备与连线](docs/PIT-UI.md)共用一个草稿，**保存分配 → 确认保存** 后才会生效。运行中也可编辑草稿，保存前请回底座安全停止并关闭手机配对。体感、踏板和仪表可以分别选择。

**只用手柄**：默认使用 G7 Pro 2.4 GHz 接收器。只连接一只 Xbox 兼容手柄，在底座点「连接并启动手柄」，按 Windows 提示授权临时体感服务。按「60° 手持快速校准」的提示操作，再点「一键回中」。普通 XInput 手柄可以提供扳机和按键，不代表能读取它的陀螺仪。

**手机转向 + 手柄油刹**：手机端用浏览器，**无需下载 App**。

1. 在「设备与通道」添加手机，选「转向」。需要在手机看仪表或点回中，就一起选「仪表盘」。保留原手柄的油刹和按键分配，保存并核对。
2. 电脑和手机接入同一可信局域网，电脑可用网线。回底座扫码，在手机网页点「连接电脑」并允许运动传感器权限，再在电脑点「启动手机转向」。
3. 手机屏幕朝自己，固定在转盘轴心附近，不要平放朝天。摆正、静止半秒，松开扳机和按键，再点「一键回中」（默认快捷键 `Ctrl + Alt + C`）。手机不用做手柄的 60° 校准。
4. 检查右转角度为正、左转为负。保持手机网页在前台。若只想用手机看仪表，不换转向来源，只将「仪表盘」分给手机。首页左下点「连接手机仪表」扫码，无需先启动或校准手柄。点「连接并启动设备」时，仪表尚未连接也会打开配对面板；不扫码不影响驾驶。

> 手机配对使用本机 HTTPS，自签证书告警需核对电脑显示的地址和 SHA-256 指纹；无法核对就不要继续。只允许可信专用网络，不做公网端口转发。二维码、配对链接和配对码含临时凭据，不要分享或公开截图。网页能打开不代表浏览器一定支持运动传感器。详见[网卡、证书与连接排障](docs/STAGE1-PHONE.md)。

### 4. 进入游戏

切到已允许的前台游戏，松开油刹，确认底座显示「方向盘输出中」。在游戏里选择虚拟方向盘，核对 **X 转向、Y 油门、Z 刹车** 和按键。Steam 版《极限竞速：地平线 4》和《欧洲卡车模拟 2》可按轴预览变更、逐次备份与还原。添加自定义游戏可选 FH5 或 BeamNG.drive 的 PC 参考向导（未实测，不写游戏文件），新游戏需另行勾选白名单。已有自定义键位时先核对，不必为了试转向而重新导入。

**模型能转不等于游戏在收输入。** 「等待手动回中」时只能预览。手机转向中断会停止输出；同一连接恢复后即使还能看到原角度，也要摆正并手动回中。换来源前先安全停止并关闭配对，结束时点「安全停止并退出」。

## 可选功能与边界

| 功能 | 怎么用 | 限制 |
| --- | --- | --- |
| 手机仪表 | 显示转角、油刹、连接与输出状态；「保持仪表水平」只改变画面 | 同时一部手机；FH4 以外不提供车速、挡位或转速 |
| FH4 实时数据 | 在游戏打开 Data Out，发往电脑本机 `127.0.0.1:31364`。在手机配对页勾选「接收 FH4 实时仪表」 | 仅接收本机数据；暂停或过期不显示旧读数 |
| [握把反馈](docs/GRIP.md) | 全局默认开，每款游戏可沿用全局或单独开关。与手机仪表可同时使用 | 目前仅 FH4 遥测触发左握把换挡和打滑短震。需唯一已绑定、可确认的实体 XInput 手柄，不是力反馈 |
| [外设库](docs/INPUT-PROVIDERS.md) | 登记 USB 串口、游戏 HID 或可信本机桥接，在首页读取能力，再按控件分配 | 支持协议 1 的串口 JSON，以及单报告、周期上报的部分标准游戏 HID；不支持任意 USB 设备 |
| 换挡与辅助 | 默认沿用主按键；有独立踏板后，可将 LT / RT 映射为降挡和升挡对应的 vJoy 键 | 可设按下、释放阈值。手刹映射为数字键，不是额外模拟轴 |

自制设备可自行描述轴、量程和按钮，无需为每个型号修改主程序。非标准协议可通过自行运行的可信桥接转换；没有内置自制板 Wi-Fi / BLE 配对驱动。已分配设备断流时停止输出，不会悄悄切回另一台。没有硬件也可用[独立模拟器](examples/Bridge/)验证协议。

## 验证范围

手机连接和纯手柄游戏驾驶已有实测，手机配合手柄在 FH4 内驾驶也曾验证。握把设置调整后已做 Windows 构建、浏览器与本机 HTTPS/WSS 测试、模拟输入断流与重连、双进程外设替换、HID 描述符和 FH4 回环数据测试。**握把短震使用模拟写入端，外设使用模拟数据；实际震感、USB 插拔、具体设备和游戏兼容性仍需实机确认。** 首次使用建议先在停车状态检查方向、松开输入、切出游戏和安全停止。

<details>
<summary>开发者：本机自测与自包含发布</summary>

在仓库根目录完成上方 Release 构建后，可运行 Windows 本机自测。报告和界面截图写入临时目录：

```powershell
$checkDir = Join-Path ([IO.Path]::GetTempPath()) ('Pad2Wheel-check-' + [guid]::NewGuid().ToString('N'))
$check = Start-Process -FilePath .\desktop-v1\bin\Release\net10.0-windows\Pad2Wheel.exe -ArgumentList ('--verify "' + $checkDir + '"') -PassThru -Wait -WindowStyle Hidden
Get-Content -LiteralPath (Join-Path $checkDir '本机验收.txt') -Encoding UTF8
if ($check.ExitCode -ne 0) { throw 'Pad2Wheel 自测失败' }
```

若要把 .NET 运行库一起打包，可在 Windows x64 的源码根目录执行以下脚本。它先构建配套服务，再发布到全新目录并生成 ZIP 和 SHA-256。不会签名、上传或安装驱动。

```powershell
powershell -NoProfile -File .\desktop-v1\Publish-Windows.ps1
```

更多测试命令见[手机与浏览器回归](docs/STAGE1-PHONE.md)和[外设模拟器与程序程序集验证](docs/INPUT-PROVIDERS.md)。

</details>

<details>
<summary>历史版本与独立震动试验</summary>

[开发交接与回测基线](docs/HANDOFF.md)和[第一阶段手机文档](docs/STAGE1-PHONE.md)保留当时的范围说明。现有外设与震动功能以[外设协议](docs/INPUT-PROVIDERS.md)及[集成短震说明](docs/GRIP.md)为准。

[旧版独立 Xbox 握把试验](m1-wheel/FH4-震动试验-Xbox/README.md)仅用于回溯，不是运行主程序的必需步骤。独立构建与自测：

```powershell
powershell -NoProfile -File .\m1-wheel\FH4-震动试验-Xbox\Build.ps1
& '.\m1-wheel\FH4-震动试验-Xbox\bin\地平线4握把震动试验.exe' --self-test
```

</details>
