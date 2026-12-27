# 冰原狼3 · 原厂 2.4G DInput 原生输入证据及诊断解析合同（未开放驾驶）

基线：Pad2Wheel 1.4.0 `cb9632f1c69d1750e3129729e6aeac616dd84ae3`。这是独立证据分支，不是 Release、不增加可选择的设备路线、不联系测试者、不打包新的诊断软件。原始资料版权属于提交者；本仓只保存统计、解析规则、源链接和独立测试，不复制或上传第三方抓包。

## 真机来源（2026-12-27 核验）

- SDL issue [#16700](https://github.com/libsdl-org/SDL/issues/16700)：提交者 2026-12-19 确认 Windows testcontroller.exe 有线按键、摇杆、扳机、gyro各轴工作；背键映射被上游修正。2.4G DInput 原始捕获来自同一公开 issue。
- [无线原始 ZIP](https://github.com/user-attachments/files/36589327/direwolf3_dongle_capture.zip)，SHA256 `9934a0aa211ad27895634c3d6a424ecb777761a66ee250a9f8e805153a44fc0f`；[有线原始 ZIP](https://github.com/user-attachments/files/36268106/direwolf3_capture.zip)，SHA256 `f258a78b80269d175d64f27c6a483bc780909d8fcbc363ca48f65c7f6bd09a79`。实际下载、内存解压、解析 USBPcap/pcapng，未保存第三方原始数据或序列号。无线抓包说明：固件5.3.1.5，原装2.4G DInput，动作按键/摇杆完成后按 FN 开空鼠并按起始静止、pitch、roll、yaw 的顺序运动；没有准确角度或参考计时。
- 固定 [SDL preview-3.5.2 Flydigi 驱动](https://github.com/libsdl-org/SDL/blob/preview-3.5.2/src/joystick/hidapi/SDL_hidapi_flydigi.c)，blob `6e6ac1cfe73749bf87210e8117fd19ce11add39b`：识别 DeviceType95、模型绕轴比例、独立LT/RT；使用其开源协议常量，未复制第三方源代码。
- 冰原狼4 Type132、Vader5 Pro Type130、八爪鱼4 Type84 与本机不同，不能按 VID/PID 泛化。

## 真实回放核验（不含实际 Windows SDL 运行、驾驶或断连）

| 项目 | 原装 2.4G DInput | 有线（仅对照） |
|---|---:|---:|
| 严格原生输入 `04 FE` 32 字节帧 | 50,854 | 40,538 |
| 严格身份 `04 FF`、byte15 EC | 5 | 2 |
| 其它 `04 FF`（拒绝） | 3 | 3 |
| 精确 DeviceType / 固件 / byte13 | 95 / 0x5315 / 0 | 95 / 0x5315 / 1 |
| 六轴全零 | 0 | 0 |
| LT独立有效离散值 0–255 | 110 | 162 |
| RT独立有效离散值 0–255 | 113 | 162 |
| LT中间值且RT零帧 | 325 | 805 |
| RT中间值且LT零帧 | 410 | 743 |
| 两扳机同时非零帧 | 0 | 0 |

无线 USBPcap 描述符直接证明 USB VID/PID 04B4:2412、bcdDevice 0x0100、4接口、MI_02厂商原生接口、IN endpoint 0x83 / OUT 0x05、Usage FFA0:0001、ReportID 04 输入 / 05 输出，均32字节（含ID）；产品字符串 Flydigi Direwolf 3。MI_03 FFEE:0000 描述符也出现在同一 USB 设备，不能单凭 Xbox通用入口匹配。输入数据仅来自该唯一厂商接口。

无线捕获54.543879秒，USBPcap主机间隔 p50/p95/p99/max=1.004/1.989/2.079/4.008ms；无重复/倒序时间、无 >150ms 或 >=250ms 间断；不宣称硬件延迟/采样率。六字段不同值数121/84/1155/343/438/337（Gx/Gy/Gz、Ax/Ay/Az），近起始2秒重力中值按 SDL 名义比例为0.99617g。按已有实验源 SDL 名义缩放及 Pad2Wheel 实验阈值，全部50854帧通过幅值/重力阈值；25.922ms通过既有25ms连续起始门槛。256个8bit油刹级别通过SDL signed16轴→SDL正半轴→Pad2Wheel8bit数学转换无误。50,854真帧逐帧回放油刹以及4类派生坏帧拒绝测试，共254,270检查。249999/250000µs断流边界为合成测试，真实USB拔除未测。

**边界：** 空鼠模式以外的动态原生六轴、双扳机同时非零、独立物理角度参考、正手坐标、量纲、游戏输出、真实断连恢复均未验证。SDL 驱动的每轴名义比例仅作离线比较。正式 1.4.0 的 `PhysicalMotionAdapter` 明确禁止将未知原始向量塞入 SI 合同。因此此分支仅提供保守解析核心，无自动校准、无 vJoy、无路由、无 HID/进程/驱动/网络 I/O，无命令构造；不能从纯解析测试推断可驾驶。

## 下一次且尽量唯一一次玩家验证

等具备冰原狼3实机的自愿玩家，先以统一应用的诊断界面完成一次：精确同态身份及原装2.4G DInput门禁；保持用户现有板载设置、自动判断无流而停止，不自动切FN/空鼠/配对/固件/模式、不争抢其它工具。先比较现有常态静止与左右约60°已知角度动作；含一轮换姿态、RT/LT独立中间+满行程+双扳机、持续流和安全断连，自动摘要。若证实物理轴向与单位，才由专门的 `IPhysicalMotionFeed` 对接现有统一校准和游戏验收。不需要让用户反复装小工具。原始抓包中有 05F5/05EB/05FA/0511 其他命令，并非其效果或安全性证据，禁止由此自动发送；未来身份询问若需要仅允许明确授权的 05EC 只读门禁。

## 本分支新增内容

`desktop-v1/FlydigiDirewolf3/RawProtocol.cs`：精确形态/身份门禁、原始向量和两个扳机独立字节解析、纯主机时钟和序号/epoch边界。仅作为未来诊断核心，无硬件读写方法、无主程序入口、无驾驶。这是为了避免重新研究相同协议，不冒充完整App刷机或驾驶功能。
`tests/Direwolf3Raw`：不依赖硬件的 .NET 测试，纯合成负例与所有256级油刹；真机结果见上方。Windows runner 无设备仅编译并执行纯核心，不代替真实硬件/SDL/vJoy测试。

可复现本地回放：`python tests/Direwolf3Raw/replay.py <已取得的精确SHA256 ZIP>`，不下载、不拷贝原始抓包、不输出身份原始字节。其算法是本报告中已执行过的源级回放整理版；CI不重新下载第三方样本。
