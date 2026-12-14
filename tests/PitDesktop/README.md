# PIT Windows 独立验收

仅在**已获授权、无人工作、已解锁的独立 Windows x64 测试桌面**运行。需要 .NET 10 SDK、Windows Desktop / ASP.NET Core 运行时及项目原有的 .NET Framework 4.8 服务编译条件。测试会移动真实鼠标、滚动滚轮并发送 Esc，不要在个人日常桌面、锁屏或无交互会话的 runner 使用；不需要管理员权限、vJoy、手柄、手机或游戏。

```powershell
powershell -NoProfile -File .\tests\PitDesktop\Verify-Isolated.ps1 -IsolatedDesktop
```

1. 先编译服务和程序，不安装或启用服务；从实际 G7Pro.exe 入口运行 `--pit-preview`，检查合成页面与布局，包括三种配色在深浅模式下的设置页、盘面、偏好重读及快捷键输入保留。
2. 单独的 PitDesktop.exe 对比同一份 G7Pro.dll 的字节，在专用临时配置中显示真实 WPF 窗口。仅关闭了后台采集、热键注册和驱动探测。用系统游标与 SendInput 验证游戏向导滚轮、真实端口、预览线、Esc、错误目标、替换取消和确认、跨视图撤销重做、显式断线、单设备多路、从衣服图标和设置切换外观、跨主题撤销和重做、切页保留、确认前配置未写入和保存重开。缺少焦点、被遮挡或找不到控件会失败，不能当作通过。
3. 检查 artifacts 下本次唯一目录的 assembly.sha256、两个 PASS.txt、PNG 和控制台诊断。PNG 来自窗口内容树，不含操作系统外框；需另看 Win11 圆角与标题栏命中、最大化/还原与任务栏边界、滚轮与滚条、切页闪跳、明暗对比以及真实动画。重复在 100%、125%、150% 环境运行，记录系统版本与分辨率。不要把数学投影测试等同于真实多屏 DPI。
4. 未调用原生输入的纯逻辑回归可在有 .NET 10 的环境运行 `dotnet run --project tests/Phone`。不能据此放行 Windows 指针、真机手感或游戏兼容性。

此测试程序不随 Pad2Wheel 发布，不创建 CI、不上传截图、不联系外部服务。

底座动效选项另验收：悬停 A 实际播放、移到 B 后只有 B 播放，移出停播；通过 Tab 可不点击即预览。预览 4 秒后停止，不改变当前配置；点击只进草稿，Esc 或取消不写入，应用才保存。关闭系统动画或启用高对比度时，不播放但仍可选。手机可在同一页点缩略图（播放/停播）和名称（选择）分别操作，应用前原背景不变；未改采样、回中或实际控制。手机的原版和关闭没有可播放的背景。浏览器面积/画布、选中、暂停和取消用 `tests/Phone/effects-browser.test.cjs`；实际 HTTPS/WebSocket 与回中的隔离用 `tests/Phone/reconnect.test.cjs`。
