# 手机控制与仪表数据：44 款预设的证据分级（研究分支）

控制与真实仪表是两条独立链路。识别、白名单、驱动接受写入不等于游戏控制成功；FH4 Steam 版曾实测控制，其他既有预设需在游戏内验证。FH5 Steam 候选已有实机 vJoy 写入接受证据，但该证据本身不证明游戏方向盘模式。任何未接入/待调查标记均不意味着不能做。

当前唯一接入 FH4：电脑本机 UDP 127.0.0.1:31364；游戏内开启 Data Out，手填地址和端口；手机配对页勾选接收仪表。原有接收器仅在引擎运行、精准游戏 ID 与前台进程匹配、授权需求有效时工作。真实速度、RPM、挡位只显示有效新鲜包。没有包则保持输入信息；不自动写游戏文件、安装插件、开放网络或更改安全门槛。Xbox PC 版本与 Steam 实测范围分开。

## 24 款原生接口证据：未接入本软件
不同游戏、版本、平台、数据版本需要独立适配与验证，以下是研究入口而非设置教程或支持承诺。
- FH5（FH4/5 设置资料）[MOZA](https://support.mozaracing.com/en/support/solutions/articles/70000625637-forza-horizon-4-5-telemetry-configuration)；[FH6](https://support.forza.net/hc/en-us/articles/51744149102611-Forza-Horizon-6-Data-Out-Documentation)、[FM2023](https://support.forza.net/hc/en-us/articles/21742934024211-Forza-Motorsport-Data-Out-Documentation)、[BeamNG](https://documentation.beamng.com/modding/protocols/) 原生 UDP。
- F1 [2020](https://f1-2020-telemetry.readthedocs.io/en/stable/telemetry-specification.html)（社区文档）、[2021](https://www.ea.com/able/resources/f1-2021/steam/telemetry)、[22](https://forums.ea.com/discussions/f1-games-franchise-discussion-en/f1-22-udp-specification/8418392)、[23](https://forums.ea.com/discussions/f1-23-en/f1-23-udp-specification/8390745)、[24](https://forums.ea.com/discussions/f1-24-general-discussion-en/f1-24-udp-specification/8369125)、[25](https://forums.ea.com/blog/f1-games-game-info-hub-en/ea-sports%E2%84%A2-f1%C2%AE25-2026-season-pack-udp-specification/12187347) 原生 UDP，各年包结构不能混用。
- [EA WRC](https://forums.ea.com/discussions/wrc-general-discussion-en/ea-sports%E2%84%A2-wrc---how-to-use-user-datagram-protocol-udp-on-pc/8365068)、[WRC Generations](https://cdn3.xsolla.com/files/uploaded/68486/28c3b888310074c353bcaf192dcc9638.pdf#page=20) 原生 UDP。
- [AC](https://store.steampowered.com/news/posts/?appids=244210&enddate=1405696985&feed=steam_community_announcements)、[ACC](https://assettocorsa.gg/1-0-8-is-out-now-on-steam/)、[AC EVO](https://github.com/albertowd/live-telemetry-evo/blob/develop/docs/SHARED_MEMORY.md)（社区资料，早期版本需核实）、[iRacing](https://sajax.github.io/irsdkdocs/telemetry/)、[RaceRoom](https://github.com/kwstudios-sweden/r3e-api)、[AMS2](https://forum.reizastudios.com/threads/telemetry-data-shared-memory.33416/)、[PCARS2](https://github.com/viper4gh/CREST2)（第三方实现）、[LMU](https://lemansultimate.com/le-mans-ultimate-releases-v1-3-update-with-final-elms-content-performance-updates/) 共享内存路线。
- [DiRT Rally](https://github.com/zh32/drtelemetry)、[DiRT Rally 2](https://github.com/nobonobo/dr2telemetry)、[DiRT 4 / GRID Legends](https://github.com/EmilB04/LumaBridge/blob/main/docs/games.md)：可复核第三方的原生 UDP 实现资料，不是我们实机验证。

## 3 款插件路线：未接入
- ETS2、ATS：[SCS Telemetry SDK](https://modding.scssoft.com/wiki/Documentation/Engine/SDK/Telemetry)。
- rFactor2：[Studio 397 资源](https://www.studio-397.com/modding-resources/)及[第三方 SDK 插件](https://github.com/TheIronWolfModding/rF2SharedMemoryMapPlugin)。

## 16 款尚无证实的通用原生路线：未接入
- DIRT 5 社区 [bridge 资料](https://github.com/EffortlessMetrics/OpenRacing/blob/main/docs/protocols/DIRT5_TELEMETRY.md)，WRC 9/10 有社区方案，不视为官方原生接口。
- CarX Drift Racing Online（专有 D-BOX 生态）、Drift Racing Online 2、Street：无已确认可直接使用的通用数据接口。
- NFS Unbound、Heat、Payback、2015、Most Wanted 2012、Rivals、Hot Pursuit 2010/Remastered：待调查；Rivals 原版游戏 [EA 说明](https://forums.ea.com/discussions/need-for-speed-franchise-discussion-en/is-there-any-peripheral-support/9353989) 不提供原生方向盘支持，其他路径研究。
- NFS SHIFT / SHIFT2：[第三方案例](https://www.symprojects.com/supported-telemetry-data) 有数据，不证明公开原生协议。
- 自定义游戏不在上述44款数目内，一律待调查。

## 验证及未来接入
新适配器需按游戏/平台/版本隔离；UDP 只监听电脑回环并验证包长度、版本、有限数值、时间戳及严格新鲜度；共享内存仅以只读方式打开已知映射；插件仅经用户选择安装。未知值用横线，不复用 FH4 挡位编码。保持独立 vJoy 控制与手机安全断开合约。每路必须经过错误包、错游戏、过期包、端口冲突、暂停/切进程、恢复、实际手机 UI 和实车数据验证，再提升支持等级。此分支不修改任何接收及控制协议。
