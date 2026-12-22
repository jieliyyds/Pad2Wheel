# Pad2Wheel 1.3.4 飞智接收器实验
这不是正式版，也不是所有飞智手柄通用适配。只尝试冰原狼 4、黑武士 5 Pro 的原装 2.4 GHz USB 接收器。按键通、程序识别、陀螺仪流、游戏输出是四件不同的事；本实验需要真机复验。黑武士 5S Pro、蓝牙、Switch、其它型号不在范围内。

1. 把原版 Pad2Wheel 暂停并退出；完整解压实验 ZIP 到新目录，双击 **Start-Flydigi-Lab.cmd**。直接运行 Pad2Wheel.exe 仍是普通界面，不会扫描飞智。
2. 接一只原装接收器并将手柄拨到 PC 接收器档、唤醒。不要切 DInput/蓝牙/Switch。按 **只读检测（不需要 vJoy）**，测试窗口约 8 秒，先静置约 2 秒，左右各转约 90°、回正，分别按下并松开 LT、RT，再按 A。结果至少应有「型号」「持续六轴帧」「观测到转动」，RT、LT 的独立按下次数、回到空档和 A 次数分别记录。没有实际观察到这些动作，驾驶入口不会点亮。可复制摘要，不含序列号或完整设备路径。只读指不触碰 vJoy、配置或固件；SDL 会按厂商公开可接管的模式和设备协商临时输入。黑武士 5 Pro 原生 V2 接口在 SDL 上游要求固件至少 7.1.4.1，并且仅在设备允许第三方接管时可读。若只剩 Xbox 通用入口，请先看 [飞智官方帮助](https://help.flydigi.com/docs/tggqkqa75afq8qfo) 的第三方映射说明；本包不会替你修改授权或建议盲目升级。实验退出后，V2 设备可能要等临时会话自行释放，再打开其它手柄工具。
3. 仅在体感、RT/LT 通过后，有已经配置的 vJoy 设备 1 才试驾驶。选一个对应的前台游戏，点 **启动 vJoy 驾驶测试**，依次做 **60° 手持校准 → 完成并回中**。用游戏现有绑定验证转向/油刹/按键。程序不写游戏文件。关闭仍在占用设备的其它工具后再试；不结束系统服务。无白名单游戏到前台、校准未完成或输入未松开，都不会输出。拔掉接收器应立即断流、回中；实验时停在安全场景。
4. 失败请只发已允许的测试摘要和遇到的步骤。不要卸载驱动、升级固件或强改第三方接管设置。飞智的增强接口未对第三方开放时，程序不会自动启用、猜测或模拟它；仅有通用 Xbox 输入不能代替它。

## 来源与可重现边界
- 基线为 Pad2Wheel 7e78d519ec0b7eb8f7692804f957461445a6b27c，普通入口配置、G7 / 普通 XInput / 手机走原有路径。
- 依赖上游 [SDL preview-3.5.2](https://github.com/libsdl-org/SDL/releases/tag/preview-3.5.2) 官方 Windows x64 DLL，ZIP SHA-256 `588b600ed82e64e32848b415d45f7f521f799a28a1c1964587e19c62db67b4bb`，[许可证](https://github.com/libsdl-org/SDL/blob/preview-3.5.2/LICENSE.txt)。
- [Flydigi HIDAPI](https://github.com/libsdl-org/SDL/blob/preview-3.5.2/src/joystick/hidapi/SDL_hidapi_flydigi.c#L184-L195) 原生主动握手上报型号 132/130 路由到内部型号 34/21；本候选严配原生 USB HIDAPI + 型号 + 04B4:2412（冰原狼 4）/ 37D7:2401（黑武士 5 Pro），非该组合不猜。USB 只说明是主机连接方式，另严格要求 SDL 标记手柄无线且两种传感器同时连续实际输出。原生手柄只有未映射才在进程内补该 GUID 的标准控件映射，不改任何设备设置。两个匹配设备同时出现拒绝。计数为收到的成对 SDL 事件；时间间隔使用 SDL 合成的传感器时钟，不是硬件时间戳。
- 冰原狼4 [原始体感上游贡献](https://github.com/libsdl-org/SDL/pull/16384) 验证了特定硬件连接，没有覆盖 Windows 每种固件/接收器组合。普通 Xbox 045E:028E 不能识别手柄型号，不从其读取体感。本版本不声称覆盖用户当时未能识别的接收器形态。
- 编译：`./desktop-v1/Publish-Windows.ps1 -WithFlydigiLab`；Windows 无手柄验收从完整解压后的文件目录运行 `Pad2Wheel.exe --verify-flydigi-134 <临时结果目录>`。仍需跑既有 `--verify-g7-input`、`--verify-input-report` 及 `--verify-game-catalog-ui` 作回归。
