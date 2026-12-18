# Pad2Wheel 的 Matrix 试跑

**不是另一套软件。** 主程序仍是 Pad2Wheel 当前版本（入口 Pad2Wheel.exe）。只有你主动打开 Start-Matrix.cmd，小接入器才会运行。只用手机或 G7 Pro，不需要接入器。不刷写固件，也不替换游戏绑定。

## 第一次接入：开发板转向，手柄管油门、刹车和按键

1. 安全退出旧版，备份 %LOCALAPPDATA%\OpenBot\G7ProWheel\V1。把源码检出到新目录并按下文编译，或完整解压已有的候选包。连接一只 XInput 手柄，保留可用的 vJoy 设备 1（X/Y/Z 和至少 14 键）。两个程序都用同一 Windows 帐号的普通权限运行。
2. 固定已刷 Matrix.3 兼容固件的微雪 ESP32-S3-Matrix。打开接入器（候选包用 **Start-Matrix.cmd**），选 USB 串口或蓝牙，再选自己的 COM 端口／蓝牙地址。轴通常先试 Z。把方向盘摆正，让板子完全停稳，按 **Enter** 确认。直到窗口显示「零点已设定」再转动；保持接入器打开。
3. 打开 **Pad2Wheel.exe**。在「设备与通道 → 添加设备 → 登记外设」选「本机桥接 · P2W」，填 **matrix-gyro**，登记并保存分配；若原配置的手机配对还开着，请先关闭。回底座「外设连接与校准 → 连接并读取」，慢转确认 wheel 值变化，再「确认身份并保存」。
4. 回设备与通道，把 matrix-gyro / wheel 分配给「转向」，油门／刹车和按键继续选 XInput 手柄。转向总行程先填 **360°**，反向可在这里勾选。保存分配。回底座启动，松开手柄输入，摆正后点「一键回中」。以后用同一路只需打开接入器和底座，不用反复登记。
5. 先在熟悉的白名单游戏中静止验收 X 转向、Y 油门、Z 刹车和按键，再开车。游戏设置和软件都先用 360°。开发板这版只覆盖实体 ±90°，**不是实体 900°**。纯陀螺仪会漂移，不等于绝对角编码器。

## 断流、换路和重新定零

先安全停止底座，再关闭接入器，把盘摆正，然后重开 Start-Matrix.cmd 并选 USB 或 BLE。首版不同时连两路，不自动切路。断流时接入器关闭桥接，底座按现有规则停止输出。重新接上后到底座重连外设或重新启动，再手动回中。若漂移到摆正也过不了回中，请安全停止后重开接入器，不要一边玩一边改变零点。Matrix.3 的蓝牙通知未经加密认证，只在可信环境选择你确认是自己的板子。

## 来源和验证

硬件协议（USB MGY1、BLE GATT UUID、14 字节帧）来自 [SunnyDay00 的 Pad2Wheel PR #2](https://github.com/jieliyyds/Pad2Wheel/pull/2) 和 Matrix.3。此候选把这些协议接到 Pad2Wheel 已有的 P2W v1 本机桥接，不引入 fork 的固件、安装工具、首页重排、程序改名、配置迁移或普通手柄扫描。桥接不访问 vJoy，只提供转向；实际输出仍由 Pad2Wheel 的既有保护控制。

### Windows x64 从源码编译（.NET 10 SDK）

在仓库根目录运行：

```powershell
powershell -NoProfile -File .\desktop-v1\Service\Build.ps1
dotnet build .\desktop-v1\G7Pro.csproj -c Release
dotnet build .\tools\MatrixBridge\MatrixBridge.csproj -c Release
```

三个命令都成功后，从 `desktop-v1/bin/Release/net10.0-windows/Pad2Wheel.exe` 和 `tools/MatrixBridge/bin/Release/net10.0-windows10.0.19041.0/Pad2Wheel.Matrix.exe` 启动，也可运行 `powershell -NoProfile -File .\desktop-v1\Publish-Windows.ps1 -WithMatrix` 自行打包。

测试：`dotnet run --project tests/Phone -- --matrix-bridge` 用内存传输验证实际解析和路由；支持本机管道的电脑可另跑 `--matrix-pipe`。它们不是 Windows 实板或游戏测试。

**为什么要按 Enter 确认停稳？** Matrix.3 只上报陀螺仪角速度，没有独立的角度参考，无法只凭恒定读数区分零偏和恒速旋转。校准要求至少 400 毫秒连续有效帧，保留选中轴原有的速度上限，同时观察三轴波动；未选轴有稳定偏移不再卡住。不在驾驶中重新估计零点。
