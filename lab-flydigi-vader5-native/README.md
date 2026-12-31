# 黑武士5 Pro 原生角度参考 V1（内部候选，暂不向玩家发放）

仅 Windows x64、原装 2.4G XInput。**没有实机900°或游戏验证。** 本候选保留严格设备门禁、7.1.5.4/7.2.2.8 版本门禁和只读的 01/07/10 各一次；既有原生流不存在时停止，不做官方摇杆映射、不刷固件、不改配对或设置、不接管驱动，不自动联网。此前临时映射不是本方案。

## 单轮操作（仅原生流已存在时）

1. 在纸上画竖直十字作为起点；手柄像握方向盘，面朝自己。只连接原装接收器，不接线。不需要进游戏、配置vJoy或手工找路径。
2. 退出空间站、Steam、Pad2Wheel及其他手柄工具；保持当前设置。打开EXE、点击开始，确认三个读取查询。若身份、占用、数据流有问题，工具会停止并自动保存说明，**无需重试**。
3. 有既有原生流才进入116秒动作：初始静置；右90及回中；左90及回中；右450及回中；左450及回中；三维姿态；独立左右扳机；同时半压；A/X与长按A；静置及后段复核。450指完整一圈加四分之一圈。每一步只做提示动作并停住等待下一步。角度是人工参考，不等于校准夹具实测。
4. 正常结束或取消时将同目录 **一个** `Vader5-Report-*.txt` 文本发给开发者即可：成功捕获时该文件内含逐帧CSV和最终摘要；早期失败仅摘要。只有文件写入异常才可能出现另存摘要与部分原始报告的两份文件，不用重测。报告不含设备路径、MAC、序列号或控制回复原文。

## 技术验证和未完成事项

- 严格 37D7:2401 / Type130 / FFA0:0001 / 33-byte unnumbered / FFEE:0000 receiver，支持经证据确认的 7.1.5.4 旧协议或 7.2.2.8 新协议 22/110/10。检查单一设备和已知竞争程序，独占打开，设备变化停止。
- **现代状态字段修正**：现代 0x10 是 claimed/0/0/0/permission；不再错误要求现代回复含有 raw enabled。claimed 时停止，不推断owner。旧固件 0x10 才含普通/raw/键鼠/第三方许可及owner。参考 [现代出厂重建源码](https://github.com/savely-krasovsky/flydigi-vader-5-pro-fw/blob/main-reconstruction-v1/main/protocol/output.c) 与 [Vader5Hub旧协议](https://github.com/Rayekkk/Vader5Hub/blob/main/src/Vader.Protocol/PadStatus.cs)。
- 每个完整 EF 状态帧保留独立原始六轴字段17/19/21及23/25/27、LT15/RT16、计数29、flags30、checksum31、阶段边界、主机QPC相对ticks/μs。Win32 report ID 0另多一字节。旧固件累加校验只观察；新固件校验不通过、清零尾、全零六轴均分别标无效。坏帧仍保存原因，绝不刷新有效时间；重复值保留而不是盲目丢弃。最长有效帧间隔超过250ms就终止，未证实设备采样时钟。所有记录的主机接收时间与物理动作参考都不足以单独宣称真实900°。
- 7.1.4.0 公共旧版实采字段回归：[tux-invader fixtures](https://github.com/TJLawInOrbit/tux-invader/tree/main/tests/data) 有线/无线各837帧，全部离线重放字段；有线837/837校验，无线2/837校验，均无本工具定义的清零尾/全零六轴。固件不同，不因此扩大真机门禁；8个具体原始样例进入编译后二进制自测，同时测试现代坏校验/清零碰撞，现代状态，QPC与真实Windows文件写入再读回。
- **原生流启动仍是独立未过真机门禁的路线**。旧7.1.5.4可见Windows第三方工具0x11暂开raw并恢复；现代7.2.2.8的0x11语义不同，无写入后readback。现代0x1C acquire可抑制原生XInput，需要许可且60秒自然过期；公开SDL支持临时接管但未给出自定义owner完整释放真机ACK。为避免冲突，本候选只读，没有发送0x11/0x1C，没有临时会话能力，不建议给本来没启动原生流的玩家盲测。下一步应独立验证明确同意、无人占用、自有owner、释放确认、异常恢复，再决定可否一轮发放。
- [SDL](https://github.com/libsdl-org/SDL/blob/main/src/joystick/hidapi/SDL_hidapi_flydigi.c)；[7.2.2.8 Windows真机RF坏帧](https://github.com/mkaliaha/openflydigi/issues/13)；[xpad-flydigi](https://github.com/AlexandreFournier/xpad-flydigi#motion-sensors)。不复制状态写入或修改固件。
