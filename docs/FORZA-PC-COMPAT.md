# FH5 Xbox App / Forza Motorsport 2023 Steam 兼容排查（未实机验收）

- FH5：官方支持 PC 自定义方向盘布局，但未承诺任意 vJoy 设备。 [Forza 官方设备说明](https://support.forza.net/hc/en-us/articles/4409263414547-FH5-Supported-Wheels-and-Devices)，[官方 Steam 控制器排查](https://support.forza.net/hc/en-us/articles/4409461535251-FH5-Wheel-input-on-Steam)，[MOZA 原厂 vJoy 适配说明（不同方案/设备，不保证 Pad2Wheel）](https://support.mozaracing.com/en/support/solutions/articles/70000625636-forza-horizon-4-5-ffb-configuration)，[CAMMUS 原厂 vJoy 自定义绑定案例](https://cammusracing.com/forza-horizon5-support/)。
- Motorsport 2023：官方确认 DirectInput 设备内置重映射；[官方 PC FAQ](https://support.forza.net/hc/en-us/articles/19789919468435-Forza-Motorsport-PC-FAQ-gamescom-2023)，[官方设备支持](https://support.forza.net/hc/en-us/articles/21424060393107-Forza-Motorsport-Supported-Wheels-and-Devices)，[官方预设/按键说明](https://support.forza.net/hc/en-us/articles/46524064744851-Forza-Motorsport-Accessibility-Support)。
- Pad2Wheel 仅允许名单中的前台游戏获得非中立 vJoy 输出。切回 Pad2Wheel、joy.cpl 或桌面会回中释放 vJoy；因此后台看到输入不能证明游戏收到。先保持游戏前台绑定，回到软件后导出诊断，查看“最近一次白名单游戏匹配”和“最近一次匹配下的 vJoy API 写入”。成功仅代表驱动 API UpdateVJD 返回 true。
- Steam 游戏内有冲突时，在该游戏属性禁用 Steam 输入；Xbox App 不使用 Steam 输入。只有原手柄与虚拟轮抢输入时才考虑 HidHide，仅隐藏已核对的原手柄设备，不隐藏 vJoy。
- FH5 若报无效方向盘配置，检查所有游戏内明确的必填项；如果连轴都抓不到，先确认实际输出和游戏设备枚举，再查方向盘类型。Pad2Wheel 输出为 X=转向、Y=油门、Z=刹车、B1..B14 独立按键。
- 本版只读取赛车控制器标记（Joystick OEM\VID_1234&PID_BEAD OEMData 首字节 0x40，HKCU/HKLM），不修改它；社区 FH4 Steam 有标记成功案例，且其他工具报告兼容副作用：[Joystick Gremlin 问题 #471](https://github.com/WhiteMagic/JoystickGremlin/issues/471)。不能把此作为 FH5 Xbox 或 FM2023 Steam 必填条件。
- 两款游戏的可靠原生配置样本、格式与实际写入验证仍缺；不可跨游戏复用 FH4 XML，不写入 Xbox WGS。
