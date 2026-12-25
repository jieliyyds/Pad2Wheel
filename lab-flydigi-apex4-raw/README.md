# Pad2Wheel · 飞智八爪鱼 4 原生输入诊断 mini 1

这是一次性独立证据工具，**不是正式版、不是方向盘驾驶包、不安装驱动、不需要 vJoy，也不修改 Pad2Wheel 的任何设置**。输入与传感器来自同一个厂商 HID 句柄，不读取通用 Xbox 输入，不模拟鼠标/摇杆体感，不输出方向盘或虚拟控制器。

## 玩家只做一次

1. 八爪鱼 4 使用原装 2.4G USB 接收器，唤醒手柄，从手柄屏幕确认 DInput（接收器图标），不是 XInput/Xbox、Switch、蓝牙或数据线。已有板载配置保持原样；不要升级固件或更改体感映射。退出飞智空间站、Pad2Wheel、Steam、游戏和其他手柄辅助程序。工具不会强制关闭任何软件。
2. 完整解压，双击 `Apex4-Native-Diagnostic.exe`，点「开始检测」。程序先核实目标 USB 祖先与专用 MI_02 厂商接口；确认为唯一目标后才会询问是否允许读取设备身份。如果同意，最多发送三次相同的 `05 EC` 只读身份查询（首个未回复时才重发）。未授权、未知型号、非2.4G、描述符变化或独占失败均停止，不继续读取动作。
3. 跟随屏幕上的 11 个动作，约40秒（静止、右转、回正、左转、换姿态、水平旋转、再次静止、分别 LT/RT 中间值和满行程、双扳机、A/B/方向键）。不要同时拨摇杆。完成或发生中断都可「复制报告」或「保存报告」并手动发送给开发者。报告不包含设备路径、MAC、序列号和逐帧数据，不会自动上传。

只把本次看见的原生数据作为候选证据：未知固件、静止时原生数据全零、非零六轴冻结、左右方向不明确、模拟扳机没有中间值等均清楚记录，不建议反复盲测或改固件。静止时角速度等于零属于正常候选状态。中间值表明扳机不是纯开关，但不能证明整段物理位移严格线性；原生计数未换算为角度，主机收到帧率不等于硬件采样率或延迟。只有实际测试玩家动作的轴可留下运动证据，未逐轴验证物理轴向、比例，也未验证 900°/游戏输出。

## 协议和证据边界

- [Flydigi Apex4 Linux 实机公开协议](https://github.com/Jackwmtr/flydigi-apex4-linux/blob/master/docs/PROTOCOL.md)：04B4:2412 DInput USB 四接口的 MI_02（Usage FFA0:0001，输入 ID04、输出 ID05）。已测设备在 2.4G 下为 DeviceType84，回包 `04 FF`、byte15=EC、固件 6.8.3.5；byte13=0 为接收器。完整状态 `04 FE` 内三陀螺仪和三加速度计、独立八位 LT/RT、按钮。同样的 VID/PID 不能单独证明型号。
- [SDL preview-3.5.2](https://github.com/libsdl-org/SDL/blob/preview-3.5.2/src/joystick/hidapi/SDL_hidapi_flydigi.c) V1 驱动、[Apex 4 上游原生传感器 PR](https://github.com/libsdl-org/SDL/pull/16813)，以及 [SDL fork 的身份回包修复](https://github.com/hifihedgehog/SDL/commit/e78f1b7c9313811558130bc04d07cc7d24736a74)：普通 04 FE 状态帧的 byte15 也可能等于 EC，因此明确要求 `04 FF`、32字节、byte15=EC。接收器产品字符串可显示 VADER3，不依据名字猜测。与 Pad2Wheel 既有 SDL 实验同一公开协议，但本 mini 独立通过 Windows HID 读取，不使用或分发 SDL DLL。
- [Windows 实机项目 ApexSenseBridge v0.6.0](https://github.com/ReynArts/ApexSenseBridge/releases/tag/v0.6.0) 确认 DeviceType84/103、固件 6.8.3.0/6.8.3.7、原生 04 FE 流；[固件/主机输入解码](https://github.com/ReynArts/ApexSenseBridge/blob/stable/src/flydigi/Apex4Input.cpp) 证明 yaw 两字节不连续、鼠标/摇杆与原生传感器不同。本工具只支持84身份的只读证据采集，103及其它版型不做动作测试。输入精确32字节，输出按已知32/64字节描述符用零填充的身份读取，不使用其中的虚拟 DualSense、反馈、设备配置或驱动操作。协议常量来自公开测量，源码为独立实现。
- 部分固件/配置只有体感启用时才发送原生运动值（[SDL 问题](https://github.com/libsdl-org/SDL/issues/16353)、[Windows实测问题](https://github.com/ReynArts/ApexSenseBridge/issues/33)）；亦有实机报告鼠标模式关闭仍可收到六轴。测试只证明当前状态的实际输入，不自动设置体感，不把零值当成可用数据。`05 F5`、切模式、固件、扳机压力等其它命令一律不发送。
- Windows CI 的 `--selftest` 验证纯逻辑：身份帧与状态伪身份区别、型号/链路、请求白名单、姿态/对向运动、原生字节偏移、静止和非零冻结、模拟中间值、拓扑/路径/描述符、无关 HID、重复设备拒绝；`--native-no-device` 验证实际 Windows 当前 PnP 枚举没有硬件时明确停止。CI 不证明真实玩家的硬件通信。
