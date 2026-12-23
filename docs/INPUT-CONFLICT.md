# 游戏里同时收到两套输入：核对与验收

**先玩，不必先装 HidHide。** 偶尔触碰键鼠后按键图标变化并不等于有故障。若手柄/方向盘图标反复跳，同时按一次走两格、转向被打断，才从该游戏详情页的「按键图标来回跳？」进入。没有方向盘选项或报「无效方向盘配置」，先检查 vJoy 输出/游戏自己的设备和必填绑定，不能只凭报错启用防抢。

| 用户动作 | Pad2Wheel 的行为 |
| --- | --- |
| 记住游戏程序 | 只保存目标。允许向这个前台游戏输出，是 Pad2Wheel 自己的游戏白名单；不改 HidHide。 |
| 游戏没有重复输入 | 不需要手动配置防抢。自定义/未实测游戏也显示症状帮助，不把兼容性标成已确认。 |
| 退出游戏、停止方向盘、在详情页开启防抢 | 复用同一游戏 EXE；确认目标游戏和接收器后才改驱动。验证程序、读取独占句柄、写前日志、写后读回。驱动确认不等于游戏实测成功。 |
| 多只/不同型号、设备身份不明、或选择的是另一输入方案 | 不替用户猜。自动规则仅支持 3537:1004 的确切 USB 接收器根和同容器的两个匹配节点，不隐藏 vJoy 或其他手柄。改用蓝牙或 109C/10FC/飞智等，不因属于 Xbox/XInput 而扩大匹配。可用应用内输入诊断。 |
| 用户自己已配 HidHide | 包括未启用的外部名单都不接管。官方客户端也可能登记自身；不能因此清空名单。 |
| 开启后仍抢 / 想还原 | 先退出再重开游戏测试，必要时将接收器重插原 USB 口。在该游戏页可以单独关闭。总闸可暂停/恢复本应用管理的游戏，不等于卸载驱动。 |
| 开启/更改中断 | 通过「恢复」退回上次中断前的规则，不必先重新选设备；若发现其他工具已改动且无法证明是本次中间态，拒绝写入。 |

**两种模式不能混用。** 已安装的官方普通模式里，应用名单放行能看到隐藏设备的程序，一般是输入转换器，不是游戏。Pad2Wheel 自管的是反向模式：只对列表里的指定游戏隐藏选定的实体接收器；P2W、vJoy 和名单外的游戏不需要加入。该驱动开关及名单是系统状态，不是每个游戏各装一份驱动。驱动访问被拒绝时本应用不会自行提权；安装驱动和修改应用自己的游戏输出名单不是同一操作。

**可查的证据**

- [HidHide v1.5.230.0 判定源码](https://github.com/nefarius/HidHide/blob/v1.5.230.0/HidHide/src/Logic.c#L517-L525)：对完整程序路径命中结果取反；[同版本控制设备](https://github.com/nefarius/HidHide/blob/v1.5.230.0/HidHide/src/ControlDevice.c#L19-L36)为独占打开。
- [HidHide 官方 FAQ](https://docs.nefarius.at/projects/HidHide/FAQ/#i-hid-my-device-but-the-application-can-still-see-it) 解释普通与反向模式、Xbox/XInput 的 USB 父节点和 HID 子节点，以及 Raw Input 等限制，不能保证每款游戏都屏蔽成功。
- [MOZA 的 FH4/FH5 经验](https://support.mozaracing.com/en/support/solutions/articles/70000625636-forza-horizon-4-5-ffb-configuration)：FAQ Q2 说明当前操控方式会在手柄与方向盘等类别之间切换；Q10 和必填项说明属于游戏布局排查。文中测试设备、驱动版本与 Pad2Wheel 不同，并非本软件免适配或必装 HidHide 的证据。
- [Forza 官方 FH5 外设清单](https://support.forza.net/hc/en-us/articles/4409263414547-FH5-Supported-Wheels-and-Devices)要求多设备场景创建自定义布局；[官方 Steam 轴向说明](https://support.forza.net/hc/en-us/articles/4409461535251-FH5-Wheel-input-on-Steam)所述为 Steam 发行环境。不要把 Steam 设置显示为 Xbox App 玩家的必经步骤。

**验收边界。** 模拟驱动用例覆盖完整受控规则、禁用/暂停、反向语义、外部配置保留和中断恢复。真机验收要分别记录：未经防抢时能否重现双响应；同一游戏开启后的变化；另一款未配置游戏是否仍能读正常实体输入；关闭后是否恢复。Steam 和 Xbox App 分开记。
