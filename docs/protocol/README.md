# P2W v1 第三方接入

固定本文描述的已实现 v1：USB 串口（Windows COM，115200 8N1）及同一用户的本机命名管道。标准 USB 游戏 HID 另走系统描述符，不套本文 JSON。设备能力与数值由外设声明；赋予它「转向、油门、刹车、按键」用途，由使用者在 Pad2Wheel 内配置。

## 先跑已有样例

- [pedals.json](../../examples/Bridge/pedals.json)：两个轴，无按键。发送到示例桥的标准输入：`{"Axes":[1024,512],"Buttons":[]}`。
- [levers.json](../../examples/Bridge/levers.json)：一个轴、两个按键。发送 `{"Axes":[35],"Buttons":[1,0]}`。
- [replacement.json](../../examples/Bridge/replacement.json)：不同身份、两个轴顺序不同，且有一个按键。发送 `{"Axes":[0,0.5],"Buttons":[0]}`。换设备后不能沿用旧物理身份。

`dotnet run --project examples/Bridge -- pedals-demo examples/Bridge/pedals.json` 启动 Windows 本机演示桥。在 Pad2Wheel 登记本机桥接名 `pedals-demo`，回底座看数值。演示桥按节拍重发控制台状态，**只用来观察输入，不要把它当成真实外设或拿去驱动游戏输出**。做真实桥时必须以新鲜上游状态生成快照；上游掉线停止发帧并断开。

## 编码与校验边界

- [设备声明](p2w-v1-descriptor.schema.json) 首发；[报告](p2w-v1-report.schema.json) 按声明顺序逐帧发送。使用 UTF-8 无 BOM，每行一个对象，行尾 LF，最多 4096 字节（不含 LF）。不要加日志与未知字段，也不要写重复对象键。整数用十进制整数表示（不要写成 `1.0` 或 `1e0`）。`Center` 和 `Ms` 均可省略或为 null；推荐稳定发送设备单调时间，或统一省略。
- Schema 检查独立对象形状，不保证可接入：轴的 `Max-Min` 须至少为 1e-8，`Center` 若存在则距离两端均至少 1e-8，控件名须跨轴键唯一，同一帧的数组长度、顺序与数值范围须符合声明。开启时设备 ID 和已确认能力必须匹配；允许相同声明重发，报告不能替代声明或冒充心跳。
- 同一次连接内 `Seq` 严格递增；相邻两帧都提供 `Ms` 时也严格递增。以主机到达时间判新鲜；已开始采样后达到 200 ms 没有新报告时，来源失效。断开或重启后需重新连接和手动回中，不自动恢复输出。Json Schema 不判时序或新鲜度。
- 这些规则不扩展输出轴数，也不把原始陀螺仪当绝对角。串口或 HID 调试口、键鼠 HID、需要主机供应私有握手的设备不因此兼容。

## 验证命令与证据等级

```text
python tests/Protocol/check_examples.py
dotnet run --project tests/Phone -- --bridges examples/Bridge
dotnet run --project tests/Phone -- --shipping <已构建的-G7Pro.dll> examples/Bridge
```

首条需 Python 的 `jsonschema`（Draft 2020-12），检验公开样例、规范快照及典型非法对象。第二条运行实际协议与映射逻辑、两个独立示例设备进程；第三条以同一份已编译程序程序集重验配置、来源替换与带输出断开。云端测试用进程标准输出代替 Windows 管道；不算 Windows 命名管道、USB 或板卡实测。

## 后续官方 BLE 桥的放行条件（本阶段不实现）

桥只传数据，不改驾驶核心：使用者明确选已配对设备，通过设备服务/特征 UUID 和可审查的数据字段描述翻译；通过当前用户的本机管道输出，不复用手机 WSS。验收时用同一 SHA 主程序，新增第二种不同轴键能力和身份的设备，仅新增配置与重分配；至少检查同名设备不混用、错特征/短帧/过期及重复通知拒绝、重连序号复位、满油时断链、重连不自动出力。通知只在变化时发布的设备，必须另有可测的新鲜度证据（设备心跳或轮询完整报告），桥不能用缓存定时续命。区分 BLE 模拟、真实 Windows GATT 与实体板三档证据。另行审查本机管道访问权限；不允许导入外部脚本或开放任意局域网端口。
