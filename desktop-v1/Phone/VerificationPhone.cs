using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    internal static void TestPhone(List<string> proof)
    {
        var address = IPAddress.Parse("192.168.31.29");
        var nic = new LanAdapter("WLAN", address, 24);
        bool Device(string name, NetworkInterfaceType kind = NetworkInterfaceType.Ethernet) =>
            LanAdapter.Eligible(name, "adapter", kind, OperationalStatus.Up, address, 24);
        Require(Device("Intel I225-V") && Device("WLAN", NetworkInterfaceType.Wireless80211), "实体有线和无线候选");
        foreach (var fake in new[] { "Clash Verge TUN", "Mihomo", "TAP-Windows Adapter V9", "VMware Network Adapter VMnet8",
            "VirtualBox", "Hyper-V", "vEthernet (WSL)", "WireGuard", "Tailscale", "ZeroTier", "虚拟网卡", "Wintun Userspace Tunnel" })
            Require(!Device(fake), "排除 " + fake);
        Require(!Device("WAN", NetworkInterfaceType.Tunnel) && !Device("Loopback", NetworkInterfaceType.Loopback) &&
            !LanAdapter.Eligible("LAN", "Intel", NetworkInterfaceType.Ethernet, OperationalStatus.Down, address, 24) &&
            !LanAdapter.Private(IPAddress.Parse("169.254.1.1")) && !LanAdapter.Private(IPAddress.Parse("172.32.1.1")) &&
            !LanAdapter.Private(IPAddress.Parse("198.18.0.1")) && !LanAdapter.Private(IPAddress.IPv6Loopback), "拒绝异常网络");
        Require(nic.LocalPeer(IPAddress.Parse("192.168.31.3")) && !nic.LocalPeer(IPAddress.Parse("192.168.32.3")) &&
            !nic.LocalPeer(IPAddress.Loopback), "只接受同一局域网");
        proof.Add("网卡：实体候选、停用、虚拟/TUN、跨子网拒绝逻辑通过；Windows 实体标志需另行实测。");

        TestDeviceMap(proof);
        TestPhoneControls(proof);
        var input = new PhoneInput();
        var setup = new ChannelSetup(ChannelSetup.PhoneMotion, Dashboard: true, Phone: input);
        var (source, mixer) = Channels.Create(setup, false);
        Require(ReferenceEquals(source, input) && mixer.Pedals.Name.Contains("扳机") &&
            mixer.Buttons.Name.Contains("按键"), "手机转向独立于手柄油刹和按键");
        var drive = new DriveSession(true);
        long start = Stopwatch.GetTimestamp();
        long At(int ms) => start + Stopwatch.Frequency * ms / 1000;
        PhoneSample Sample(int ms, double degrees = 0, double? gravity = null)
        {
            double radians = (gravity ?? degrees) * Math.PI / 180;
            return new PhoneSample(ms + 1, ms, degrees, default, new(9.81 * Math.Cos(radians), 9.81 * Math.Sin(radians), 0), At(ms));
        }
        Require(!drive.AcceptPhone(Sample(0, double.NaN)) && !drive.AcceptPhone(Sample(0) with { Gravity = default }),
            "拒绝无效六轴和角度");
        var test = new DriveSession(true);
        var mailbox = new CenterMailbox();
        RemoteCenter Press(int ms, CancellationToken token = default)
        {
            var ticket = new RemoteCenter(ms, At(ms), token);
            mailbox.Submit(ticket);
            return ticket;
        }
        void Tick(int ms, double angle = 0, double velocity = 0, Pad pad = default)
        {
            test.AcceptPhone(Sample(ms, angle) with { Gyro = new(0, 0, velocity) });
            bool fresh = test.UpdateInput(At(ms), true, false, pad);
            mailbox.Process(test, At(ms), fresh, pad);
        }
        var tap = Press(0);
        Tick(0, 0, 12);
        for (int t = 20; t <= 300; t += 20) Tick(t);
        Require(tap.State == "queued" && test.Stage == 3 && !test.MaySend(true, default), "轻触扰动不可提前接通");
        Tick(340);
        Require(tap.State == "accepted" && test.Stage == 4, "一次手动请求通过原静止门槛");
        var again = Press(360);
        Tick(360, 1, 8);
        Require(again.State == "moving" && test.Stage == 4, "不能用现有第 4 阶段误报二次回中成功");
        test.PhoneInterrupted();
        var turnPress = Press(380);
        Tick(380);
        Tick(400, 3, 20);
        Require(turnPress.State == "moving" && test.Stage == 3, "转动取消请求");
        var heldPress = Press(420);
        Tick(420, pad: new Pad { Buttons = 1 });
        Require(heldPress.State == "release", "按键未松时明确拒绝");
        var expired = Press(440);
        for (int t = 440; t <= 1200; t += 20) Tick(t, 0, 7);
        Require(expired.State == "expired", "等待时间有限");
        using var disconnected = new CancellationTokenSource();
        var oldPress = Press(1220, disconnected.Token);
        Tick(1220);
        disconnected.Cancel();
        Tick(1240);
        var gapPress = Press(1260);
        Tick(1260);
        Tick(1520);
        for (int t = 1540; t <= 601540; t += 20) Tick(t);
        Require(oldPress.State == "cancelled" && gapPress.State == "cancelled" && test.Stage == 3,
            "断线或间断取消，静置不自动回中");
        var newPress = Press(601560);
        Tick(601560);
        for (int t = 601580; t <= 1201580; t += 20) Tick(t);
        Require(newPress.State == "accepted" && test.MaySend(true, default), "保持静止且帧正常不会失效");
        proof.Add("手机回中：触碰扰动、运动拒绝、按键、超时、断线取消和模拟 10 分钟静置通过。");
        // Manual center can differ from both the page origin and the uncorrected
        // gyro angle. A feedback pause must preserve the corrected preview only.
        var heldPose = new DriveSession(true);
        void Pose(int ms, double degrees, double bias = 0, long stream = 1)
        {
            var frame = Sample(ms, 137 + degrees + bias, degrees) with { StreamId = stream };
            Require(heldPose.AcceptPhone(frame), "record held pose");
            Require(heldPose.UpdateInput(At(ms), true, false, default), "held pose is fresh");
        }
        Pose(0, -15);
        for (int t = 20; t <= 420; t += 20) Pose(t, 0);
        Require(heldPose.Center(true, default), "manual zero differs from initial pose");
        for (int t = 440; t <= 300440; t += 20) Pose(t, 30, 5);
        Require(Math.Abs(heldPose.Angle - 30) < .001 && heldPose.MaySend(true, default), "five minutes at corrected +30 degrees");
        var delayedPress = new RemoteCenter(101, At(300440), CancellationToken.None, heldPose.CenterEpoch);
        heldPose.PhoneInterrupted();
        Require(heldPose.Preview == null && heldPose.Angle == 0 && !heldPose.MaySend(true, default), "interrupt immediately disarms");
        Pose(300865, 30, 5);
        delayedPress.Process(heldPose, At(300865), true, default);
        Require(delayedPress.State == "cancelled", "old press cannot cross the interruption before its first control tick");
        void CheckPreview(double expected)
        {
            Require(heldPose.Preview is double angle && Math.Abs(angle - expected) < .001 &&
                heldPose.Stage == 3 && heldPose.Angle == 0 && !heldPose.MaySend(true, default), "preview reference only, never rearms");
        }
        CheckPreview(30);
        int stepAt = 300865;
        for (int n = 1; n <= 90; n++) Pose(stepAt += 20, 30 + 4 * n, 5);
        CheckPreview(390);
        heldPose.PhoneInterrupted();
        Pose(stepAt += 425, 390, 5);
        CheckPreview(390);
        for (int n = 1; n <= 90; n++) Pose(stepAt += 20, 390 - 4 * n, 5);
        CheckPreview(30);
        // A new transport starts its own cumulative counter. No valid reference
        // survives, even if the first new reading happens to be the old +30 pose.
        for (int n = 0; n < 22; n++) Pose(stepAt += 20, 30, -167, 2);
        Require(heldPose.Preview == null && !heldPose.MaySend(true, default), "new stream has no implicit center");
        for (int n = 0; n < 22; n++) Pose(stepAt += 20, 0, -167, 2);
        Require(heldPose.Center(true, default) && heldPose.MaySend(true, default), "explicit center on new stream");
        Pose(stepAt += 20, 30, -167, 2);
        Require(Math.Abs(heldPose.Angle - 30) < .001, "new zero uses only the explicitly centered stream");
        Pose(stepAt += 20, 30, -167, 3);
        Require(heldPose.Stage == 3 && heldPose.Preview == null && !heldPose.MaySend(true, default),
            "unexpected stream change cannot inherit steering permission");
        proof.Add("偏角：模拟保持 30° 五分钟，反馈中断、多圈往返、旧回中取消、重连后无隐式零点通过。");
        var quick = new DriveSession(true);
        quick.AcceptPhone(Sample(0, 137));
        int k = 0;
        foreach (double target in new double[] { 4, -4, 2, -2, 0, 0 })
        {
            quick.AcceptPhone(Sample(++k * 16, 137 + target));
            Require(quick.Preview == target && quick.Angle == 0 && !quick.MaySend(true, default),
                "快速换向预览不接通 vJoy");
        }
        quick.PhoneInterrupted();
        Require(quick.Preview == null, "中断清除预览");
        for (int ms = 112; ms <= 512; ms += 16) quick.AcceptPhone(Sample(ms, 0));
        quick.Center(true, default);
        Require(quick.MaySend(true, default) && quick.Preview == null, "已回中采用真实角度");
        k = 0;
        foreach (double target in new double[] { 4, -4, 2, -2, 0, 0 })
        {
            quick.AcceptPhone(Sample(512 + ++k * 16, target));
            Require(Math.Abs(quick.Angle - target) < .001 && quick.Preview == null, "每帧响应小幅快转、反转与停止");
        }
        // A clockwise 60° sweep at 60 Hz followed by rest. The old screen-axis
        // error integrated X=0; after centering it moved solely by gravity correction.
        var oldAxis = new DriveSession(true);
        var screenAxis = new DriveSession(true);
        var uncentered = new DriveSession(true);
        for (int ms = 0; ms <= 400; ms += 20)
            foreach (var d in new[] { oldAxis, screenAxis, uncentered }) d.AcceptPhone(Sample(ms));
        oldAxis.Center(true, default);
        screenAxis.Center(true, default);
        double oldAtStop = 0;
        int catchup = -1;
        for (int n = 1; n <= 133; n++)
        {
            double z = n <= 12 ? -300 : 0;
            double physicalAngle = n <= 12 ? 5 * n - 2.5 : 60;
            var f = Sample(400 + (int)Math.Round(n * 1000.0 / 60), physicalAngle) with
                { Gyro = new Vec(0, 0, z) };
            oldAxis.AcceptPhone(f with { Angle = 0 });
            screenAxis.AcceptPhone(f);
            uncentered.AcceptPhone(f);
            Require(Math.Abs(screenAxis.Angle - physicalAngle) < .001 && uncentered.Preview == physicalAngle &&
                uncentered.Angle == 0 && !uncentered.MaySend(true, default), "60° 急转、停止和预览输出隔离");
            if (n == 13) oldAtStop = oldAxis.Angle;
            if (n >= 13 && oldAxis.Angle >= 57 && catchup < 0) catchup = (int)Math.Round((n - 13) * 1000.0 / 60);
        }
        Require(oldAtStop < 21 && catchup > 400, "重现错轴时只靠重力追赶");
        proof.Add($"60 Hz 模拟右转 60°：停下时原错轴 {oldAtStop:F1}°，再过 {catchup} ms 到达 57°；新轴同一帧 {screenAxis.Angle:F1}°。非真机延迟。");
        var meter = new PresentationMeter();
        for (int frame = 0; frame <= 60; frame++)
        {
            long at = 6000 + frame * 100;
            Require(meter.Tick(at, frame, at - 30, 6000) && !meter.Tick(at + 1, frame, at - 30, 6000), "帧时间戳去重");
        }
        Require(meter.Fps == 60 && meter.ReceiveToFrameMs == 5 && meter.Skipped == 0, "60 帧/秒与 5ms 软件呈现");
        for (int frame = 1; frame <= 30; frame++) meter.Tick(12000 + frame * 200, 60 + frame, 11970, 6000);
        Require(meter.Fps == 30 && meter.Skipped == 30, "重复渲染和样本率分开统计");
        proof.Add("首页：换向、停止、未回中预览与输出隔离、帧去重、软件时延和重复帧计数通过。");
        drive.AcceptPhone(Sample(0));
        drive.Center(true, default);
        Require(!drive.MaySend(true, default), "未停稳不可接通");
        for (int ms = 20; ms <= 400; ms += 20) drive.AcceptPhone(Sample(ms));
        foreach (var held in new[] { new Pad { Brake = 10 }, new Pad { Throttle = 8 }, new Pad { Buttons = 1 } })
        {
            drive.Center(true, held);
            Require(!drive.MaySend(true, held), "松开按键与扳机才能回中");
        }
        drive.Center(true, default);
        Require(drive.MaySend(true, default), "手动回中后可接入");
        for (int ms = 500; ms <= 1400; ms += 100) drive.AcceptPhone(Sample(ms, (ms - 400) * .45));
        Require(Math.Abs(drive.Angle - 450) < .001, "100ms 丢包间隔仍保留多圈累计角度");
        Require(Profiles.Forza.Output(drive.Angle) == 1 && Profiles.Forza.Output(-drive.Angle) == -1 &&
            Profiles.Forza.Output(1.4) == 0, "满舵、死区沿用游戏配置");
        drive.AcceptPhone(Sample(1420, 450, 445));
        Require(drive.Angle is > 445 and < 450, "重力按最近一圈小幅纠偏");
        Require(!drive.AcceptPhone(Sample(1410, 0)), "拒绝旧样本");
        drive.UpdateInput(At(1420), true, false, default);
        Require(!drive.UpdateInput(At(1670), true, false, default) && drive.Recenter &&
            !drive.MaySend(true, default) && drive.Angle == 0, "断流 250ms 归中并停发");
        for (int ms = 1680; ms <= 2100; ms += 20) drive.AcceptPhone(Sample(ms, 360));
        Require(!drive.MaySend(true, default), "数据恢复不可自动接通");
        drive.Center(true, default);
        Require(drive.Angle == 0 && drive.MaySend(true, default), "新基准手动回中");
        drive.AcceptPhone(Sample(2350, 800));
        Require(!drive.MaySend(true, default) && drive.Recenter, "长间隔先恢复新帧仍须回中");
        input.Offer(Sample(2360));
        input.Open(CancellationToken.None);
        Require(input.Drain(_ => throw new Exception()) && input.Diagnostic == null,
            "启动丢弃旧样本，但不误报断线");
        input.Offer(Sample(2370));
        input.Interrupt();
        Require(!input.Drain(_ => throw new Exception()), "断线清空积压帧");
        input.Offer(Sample(2400) with { Sequence = 1 });
        input.Offer(Sample(2410) with { Sequence = 3 });
        var timing = input.Intervals;
        Require(timing.Skipped == 2 && timing.Sensor == 5 && Math.Abs(timing.Arrival - 10) < .01, "分别统计发送缺号和邮箱覆盖");
        int count = 0;
        Require(input.Drain(f => { Require(f.At == At(2410), "只消费新鲜帧"); count++; }) && count == 1, "最新值邮箱");
        drive.PhoneInterrupted();
        Require(!drive.IsFresh(At(2410)) && !drive.MaySend(true, default), "主动断开立即归中");
        proof.Add("手机：六轴检查、多圈、网络抖动、重力纠偏、手动回中、扳机门槛、断线停发与恢复保护通过。");
    }

    private static void TestPhoneControls(List<string> proof)
    {
        var empty = new HomeInputScan([], [], true, null, false);
        var full = ConnectionPlan.Layout(ConnectPlan.PhoneFull, DeviceMap.Default, false);
        var turnOnly = ConnectionPlan.Layout(ConnectPlan.Phone, DeviceMap.Default, false);
        Require(full.Valid && full.CanStart && full.Devices == Source.Phone && !full.UsesPad &&
            full.Steering == Source.Phone && full.PhonePedals && full.PhoneButtons && full.PhoneHandheld && full.Dashboard == Source.None &&
            ConnectionPlan.Resolve(ConnectPlan.PhoneFull, full, empty)?.Kind == HomeInputKind.Phone,
            "纯手机方案无需物理手柄或仪表权限");
        Require(!turnOnly.UsesPad && !turnOnly.UsesPhoneControls && !turnOnly.PhoneHandheld &&
            turnOnly.Bind(new PhoneInput()).Pedals == ChannelSetup.Off &&
            turnOnly.Bind(new PhoneInput()).Buttons == ChannelSetup.Off &&
            ConnectionPlan.Layout(ConnectPlan.PhoneXbox, DeviceMap.Default, true).UsesPad &&
            !ConnectionPlan.Layout(ConnectPlan.PhoneXbox, DeviceMap.Default, true).UsesPhoneControls,
            "旧手机纯转向、手机+实体手柄的权限不变");
        var profile = Profiles.Forza;
        Require(profile.Range==900&&profile.Output(90,true)==1&&profile.Output(-90,true)==-1&&
            profile.Output(0,true)==0&&profile.Output(1.4,true)==0&&profile.Output(90)<1&&
            profile.Output(45,true)>0.4&&profile.Output(45,true)<0.6&&
            (profile with {Curve="soft"}).Output(45,true)<profile.Output(45,true),
            "纯手机±90°满舵、零点/死区/曲线，保留原游戏900°范围和旧输出");
        Require(!full.Assign(Role.Buttons,Source.None).PhoneHandheld,"部分手机触控不擅自覆盖实体轮行程");
        var outputs=LogicalOutput.Table(full);
        Require(outputs.Where(x=>x.Assigned).Select(x=>x.Id).SequenceEqual(["X","Y","Z","B1","B2","B3","B7"]) &&
            !GuideRow.Build(full,true).Any(g=>g.Id=="start" && g.Output.Id=="B3"),
            "真实触屏输出：XYZ+手刹升降挡暂停，无虚假按键");
        var converted=full.Add(Source.G7).Assign(Role.Steering,Source.G7);
        Require(converted.Valid&&!converted.UsesPhoneControls&&converted.Pedals==Source.None&&converted.Buttons==Source.None,
            "改变转向来源不会保留悬空手机触控");
        Require(!full.Remove(Source.Phone).UsesPhoneControls, "移除手机清掉触控");
        var root=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"p2w-full-phone-"+Guid.NewGuid().ToString("N"));
        try
        {
            var profiles=new Profiles(root);
            var draft=new RoutingDraft(profiles.Devices);
            draft.Stage(full);
            Require(profiles.Devices==DeviceMap.Default && draft.Dirty,
                "选择全控草稿不会改动当前设备方案");
            draft.Commit(profiles,false);
            Require(new Profiles(root).Devices==full && !full.UsesPad, "手机全控持久化完整，仅保存后生效");
        }
        finally { if(System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root,true); }

        var phone=new PhoneInput(true,true);
        try { full.Bind(new PhoneInput()); throw new Exception("旧配对不能获得触控权限"); }
        catch(InvalidOperationException) {}
        int physicalReads=0;
        var fake=new XInputPad(()=>throw new Exception("不能打开物理手柄"),(out Pad p,out bool multiple)=>
        {physicalReads++;p=default;multiple=false;return true;});
        var setup=full.Bind(phone);
        Require(setup.PhoneHandheld&&!turnOnly.Bind(new PhoneInput()).PhoneHandheld,"真实启动参数只给纯手机180°");
        var (source,mixer)=Channels.Create(setup,false,fake);
        Require(ReferenceEquals(phone,source) && mixer.GripSlot==-1 && mixer.Pedals.Name=="手机触控油刹" &&
            mixer.Buttons.Name=="手机触控按键", "全控读取同一认证来源，不开启 XInput");
        mixer.Pedals.Open();mixer.Buttons.Open();phone.Open(CancellationToken.None);
        long start=Stopwatch.GetTimestamp();
        long At(int ms)=>start+Stopwatch.Frequency*ms/1000;
        void Put(int ms,byte gas=0,byte brake=0,uint keys=0)=>phone.OfferControls(At(ms),gas,brake,keys);
        bool Read(int ms,out Pad pad)=>mixer.Read(At(ms),out pad,out _);
        Put(1,255,255,PhoneInput.TouchKeyMask);
        Require(!Read(2,out var p) && p.Throttle==0 && p.Brake==0 && p.Buttons==0,
            "新会话不能继承按住的旧触控");
        Put(3);
        Require(Read(4,out p)&&p.Throttle==0&&p.Brake==0&&p.Buttons==0,"先收到完整松开状态");
        Put(5,144,92,PhoneInput.TouchKeyMask);
        Require(Read(6,out p)&&p.Throttle==144&&p.Brake==92&&p.Buttons==0x47&&physicalReads==0,
            "模拟量双踏板与四键同一快照保持");
        Put(7,42,63,4);
        // The two readers in one control tick must not split different state frames.
        var pedal=mixer.Pedals.Read(At(8));
        Put(9,0,0,0);
        var button=mixer.Buttons.Read(At(8));
        Require(pedal.Throttle==42&&pedal.Brake==63&&button.Buttons==4&&Read(10,out p)&&p.Buttons==0,
            "同一轮读取同批状态，下一轮及时松开");
        Put(11,255,255,0x47);
        phone.Offer(new PhoneSample(1,11,0,default,new(9.81,0,0),At(11)));
        Require(!Read(261,out p) && p.Throttle==0 && p.Brake==0 && p.Buttons==0 &&
            !phone.Drain(_=>throw new InvalidOperationException("过期输入不应消费")),
            "触控断流 250ms 归零并撤销运动会话");
        Put(262,255,42,2);
        Require(!Read(263,out p),"断流后不能自动恢复按住的油门");
        Put(264);
        Require(Read(265,out p)&&p.Buttons==0,"恢复要先全松");
        Put(266,255,1,1);
        phone.Interrupt();
        Require(!Read(267,out p)&&p.Throttle==0&&p.Brake==0&&p.Buttons==0,"断线立即归零");
        phone.Open(CancellationToken.None);
        Put(300);
        Put(550,15,255,3);
        Require(!Read(551,out p)&&!phone.Drain(_=>{}),"即使在控制循环前已恢复，250ms缺口仍然被锁存");

        // Read -> normal change / interrupt / expiry before native write.
        // The real engine checks this lease after foreground/vJoy acquisition,
        // never reusing a previously sampled pressed pedal.
        var lease=new PhoneInput(true,true);
        lease.Open(CancellationToken.None);
        lease.Offer(new PhoneSample(1,560,0,default,new(9.81,0,0),At(560)));
        lease.OfferControls(At(560),0,0,0);
        lease.OfferControls(At(561),120,35,2);
        Require(lease.ReadControls(At(562)).Connected&&
            lease.CheckControls(At(562),At(563))==PhoneInput.ControlLease.Current,"current authenticated press");
        lease.OfferControls(At(564),120,35,2);
        Require(lease.CheckControls(At(562),At(565))==PhoneInput.ControlLease.Current,"same-value renewal does not stutter the engine");
        lease.OfferControls(At(566),0,0,0);
        Require(lease.CheckControls(At(562),At(567))==PhoneInput.ControlLease.Changed,"normal release cannot replay older press");
        // Neutral captured for a manual center, then a new press before the
        // center action. This must also be guarded outside a whitelisted game.
        lease.ReadControls(At(568));
        bool centeredOnOldZero=false;
        lease.OfferControls(At(569),0,0,2);
        Require(!lease.WithCurrentControlsForCenter(At(568),()=>centeredOnOldZero=true,At(570))&&!centeredOnOldZero,
            "过期零快照不能授权回中（包括没有前台游戏）");
        lease.OfferControls(At(571),0,0,0);
        lease.ReadControls(At(572));
        Require(lease.WithCurrentControlsForCenter(At(572),()=>centeredOnOldZero=true,At(573))&&centeredOnOldZero,
            "当前已验证的零快照才可执行本地回中");
        lease.Interrupt();
        lease.OfferControls(At(574),0,0,0);
        Require(lease.CheckControls(At(572),At(575))==PhoneInput.ControlLease.Revoked,"interruption after mixer read cannot send even after new neutral");
        lease.Drain(_=>{});
        lease.Offer(new PhoneSample(2,576,0,default,new(9.81,0,0),At(576)));
        lease.OfferControls(At(577),255,0,1);lease.ReadControls(At(578));
        Require(lease.CheckControls(At(578),At(827))==PhoneInput.ControlLease.Revoked,"touch lease expires after capture before write");
        lease.Drain(_=>{});
        lease.Offer(new PhoneSample(3,830,0,default,new(9.81,0,0),At(830)));
        lease.OfferControls(At(830),0,0,0);lease.OfferControls(At(1030),255,0,0);lease.ReadControls(At(1031));
        Require(lease.CheckControls(At(1031),At(1080))==PhoneInput.ControlLease.Revoked,"motion expires after capture even with fresh touch");

        // Portrait/unacknowledged geometry deliberately sends a zero touch
        // lease and roundtrips but never an IMU sample. Even a desktop
        // manual center request cannot establish a steering baseline then.
        var portrait=new PhoneInput(true,true);
        portrait.Open(CancellationToken.None);
        portrait.OfferControls(At(580),0,0,0);
        portrait.ReadControls(At(581));
        var portraitDrive=new DriveSession(true,false,true);
        bool portraitFresh=portraitDrive.UpdateInput(At(581),true,false,default);
        bool portraitAuthorized=false;
        Require(!portraitFresh&&!portraitDrive.Center(portraitFresh,default)&&
            !portrait.WithCurrentControlsForCenter(At(581),()=>portraitAuthorized=true,At(582))&&
            !portraitAuthorized&&!portraitDrive.MaySend(false,default),
            "竖屏只传零触控而没有六轴时，电脑回中也不能建立基准/输出");

        var drive=new DriveSession(true,false,true);
        PhoneSample Sample(int ms)=>new(ms+1,ms,0,default,new(9.81,0,0),At(ms),StreamId:1);
        for(int ms=600;ms<=1000;ms+=20) Require(drive.AcceptPhone(Sample(ms)),"手机六轴进入现有估计器");
        Require(!drive.Center(true,new Pad{Throttle=1})&&!drive.Center(true,new Pad{Buttons=2}) &&
            drive.Center(true,default),"触控必须完全松开才能回中");
        Require(!drive.MaySend(true,new Pad{Buttons=1})&&!drive.MaySend(true,new Pad{Throttle=1})&&
            drive.MaySend(true,default)&&drive.MaySend(true,new Pad{Throttle=123,Brake=45,Buttons=3}),
            "首次进入游戏前禁止按住，接通后三通道可并行输入");
        Require(drive.UpdateInput(At(1000),true,false,default),"正常全控状态");
        drive.ResetGate(); // Same gate reset used when whitelist foreground changes.
        Require(!drive.MaySend(true,new Pad{Buttons=4})&&drive.MaySend(true,default),
            "切换前台不带着旧按键重新接通");
        // Game A was sending, then game B becomes foreground and resets the
        // gate. The previously captured neutral may open B only provisionally.
        int sameCenter=drive.CenterEpoch;
        drive.ResetGate();bool beforeNewGame=drive.OutputGateActive;
        Require(!beforeNewGame&&drive.MaySend(true,default),"new target first neutral gate");
        drive.RecheckGateAfterTouchChange(true,beforeNewGame,sameCenter);
        Require(!drive.MaySend(true,new Pad{Buttons=4})&&drive.MaySend(true,default),
            "旧游戏仍live时切白名单目标，读后新按下不能继承旧零许可");
        bool ongoing=drive.OutputGateActive;
        drive.RecheckGateAfterTouchChange(true,ongoing,sameCenter);
        Require(ongoing&&drive.MaySend(true,new Pad{Throttle=128,Brake=17,Buttons=2}),
            "既已接通的同一目标正常触控变化不会强制重复回中");
        Require(!drive.UpdateInput(At(1001),false,false,default)&&drive.Stage==3&&!drive.MaySend(false,default),
            "即便六轴仍新鲜，触控失效也立即作废回中基准");
        for(int ms=1020;ms<=1400;ms+=20) drive.AcceptPhone(Sample(ms));
        Require(drive.UpdateInput(At(1400),true,false,default)&&!drive.MaySend(true,default)&&
            drive.Center(true,default)&&drive.MaySend(true,default),
            "恢复必须再次手动回中（不同于实体手柄短暂停顿）");
        proof.Add("手机全控：无物理手柄方案、原模式回归、配置草稿保存、真实输出槽、触控全状态速度/按键、原子读取、250ms归零、回中与白名单门槛合成测试。");
    }

    private static void TestDeviceMap(List<string> proof)
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pad2wheel-map-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Profiles(folder);
            Require(store.Devices == DeviceMap.Default && store.Devices.Bind(null) == ChannelSetup.Default, "旧版自动迁移");
            var phone = new PhoneInput();
            var map = store.Devices.Add(Source.Phone).Assign(Role.Steering, Source.Phone);
            store.SaveDevices(map);
            Require(new Profiles(folder).Devices == map && map.Dashboard == Source.None, "加手机、只替换转向、持久化");
            var dashboard = map.Assign(Role.Dashboard, Source.Phone).Assign(Role.Steering, Source.G7);
            Require(dashboard.Bind(null).Dashboard && dashboard.Bind(null).Steering == ChannelSetup.G7ProMotion, "独立仪表盘");
            foreach (bool pedals in new[] { false, true })
            foreach (bool buttons in new[] { false, true })
            {
                bool online = true;
                var fake = new XInputPad(() => { }, (out Pad pad, out bool multiple) =>
                {
                    pad = new Pad { Brake = 18, Throttle = 91, Buttons = 5 };
                    multiple = false;
                    return online;
                });
                var custom = map.Assign(Role.Pedals, pedals ? Source.Pad : Source.None)
                    .Assign(Role.Buttons, buttons ? Source.Pad : Source.None);
                store.SaveDevices(custom);
                var saved = new Profiles(folder);
                var (motion, mixer) = Channels.Create(saved.Devices.Bind(phone), true, fake);
                mixer.Pedals.Open();
                mixer.Buttons.Open();
                Require(ReferenceEquals(motion, phone) && mixer.Read(1, out var values, out _) &&
                    values.Brake == (pedals ? 18 : 0) && values.Throttle == (pedals ? 91 : 0) &&
                    values.Buttons == (buttons ? 5u : 0u) && fake.Reads == (pedals || buttons ? 1 : 0),
                    "扳机按键独立启用，禁用时不读设备");
                online = false;
                Require(mixer.Read(2, out var neutral, out _) == (!pedals && !buttons) && neutral.Brake == 0 &&
                    neutral.Throttle == 0 && neutral.Buttons == 0, "关闭通道不同于设备离线");
            }
            var removed = map.Remove(Source.Phone);
            Require(!removed.CanStart && !removed.UsesPhone && removed.Pedals == Source.Pad, "移除仅清除相关绑定");
            static bool Refuses(Action invalid)
            {
                try { invalid(); return false; } catch (InvalidOperationException) { return true; }
            }
            Require(Refuses(() => map.Bind(null)) && Refuses(() => removed.Bind(null)) &&
                Refuses(() => dashboard.Assign(Role.Buttons, Source.Phone)) && Refuses(() => map.Add(Source.Phone)) &&
                Refuses(() => removed.Assign(Role.Steering, Source.Phone)) &&
                Refuses(() => store.SaveDevices(map with { Devices = (Source)8 })), "拒绝失配或重复设备");
            foreach (string bad in new[] { "{", "{}", "{\"Version\":1,\"Devices\":3,\"Steering\":4,\"Buttons\":2,\"Pedals\":2,\"Dashboard\":0}" })
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "devices.json"), bad);
                var safe = new Profiles(folder);
                Require(safe.InvalidDevices && !safe.Devices.CanStart && safe.Devices == DeviceMap.Empty, "损坏配置禁止启动");
            }
        }
        finally { if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true); }
        proof.Add("设备：迁移、添加、移除、独立启用油刹与按键、仪表、文件往返、异常配置和缺失来源保护通过。");
    }
}
