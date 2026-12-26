# 黑武士5 Pro 原生输入独立诊断（内部候选）

未做真机测试，不代表正式支持。禁止在元旦前发给玩家；须开发者审核。仅 Windows x64，原装 2.4G，不能用有线、蓝牙或底座替代。正常退出其他手柄/游戏程序，不修改体感或第三方接管设置。双击 EXE 开始，明确同意三个独立读取请求后，若本已有 EF 原生流，完成约 110 秒动作。结果自动汇总并尝试保存到同一目录（Vader5-Report-日期时间.txt）；若保存失败，复制或手动保存。无流、冲突、未知架构、超时或有效帧断流时直接停止并保留结果；无需切换模式或反复重试。

仅 37D7:2401/Type130/FFA0:0001/33byte unnumbered/FFEE:0000 marker。Windows MI1/MI2 差异已考虑。仅 01(一次身份读取)、07(一次架构读取)、10(一次状态读取)；无后续心跳、无 11/1C、无配置/固件/配对/驱动/输出操作。仅精确已获公开实测的固件 7.1.5.4（旧，且必须收到明确旧协议回复）或 7.2.2.8（现代，架构 22/110/10）。旧累加校验仅观察，现代检查原生帧及查询回复的8位累加校验；Windows固定长度无法辨别真短帧，末字节0且累加匹配只标歧义，不证明短帧。即使CRC正确仍检查清零尾和六轴全零；110秒>已公开约60秒流失风险提示。报告无身份标识、设备路径或原始帧。

原始证据：https://github.com/libsdl-org/SDL/pull/16960 、https://github.com/libsdl-org/SDL/pull/16962 、https://github.com/HeyOkay/HaloBattery/issues/191 、https://github.com/krisgfx9/Wireless-Device-Battery-Monitor/issues/4747 、https://github.com/uiltonlopes/flydigi-space-station-mac/issues/1 、https://github.com/mkaliaha/openflydigi/issues/13 、https://github.com/BANANASJIM/padctl/issues/526 。

查询采用 SDL Windows 真机修复中已验证的空载荷 length=2、未编号 ID0 和 Windows padding，不模仿另一 GPA6 固件回放或 Mac 程序的校验请求形式。GPA6 回放/解析资料支持 01/10 payload25 与 07 payload6 的紧凑或尾部校验回复；Windows SDL 真机记录未公开完整 ACK 原始样本，因此现代回复无法验证时停止，保留原因，不重发或换格式。参考 https://github.com/mkaliaha/openflydigi/blob/354edecd10206e0bd29a8fe57598a0114d23562d/flydigi/gpa6.py#L127-L148 。
