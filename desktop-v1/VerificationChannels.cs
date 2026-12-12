using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    private sealed class FakePedals(PedalReading reading) : IPedalSource
    {
        internal PedalReading Reading = reading;
        public string Name => "模拟踏板";
        public void Open() { }
        public PedalReading Read(long now) => Reading;
    }

    private sealed class FakeButtons(ButtonReading reading) : IButtonSource
    {
        internal ButtonReading Reading = reading;
        public string Name => "模拟按键";
        public void Open() { }
        public ButtonReading Read(long now) => Reading;
    }

    internal static void TestChannels(List<string> proof)
    {
        // 一只 XInput 手柄供两个通道：同一轮只读一次，绑定只做一次。
        int binds = 0;
        var source = new Pad { Throttle = 200, Brake = 30, Buttons = 0b101 };
        bool online = true, several = false;
        var shared = new XInputPad(() => binds++, (out Pad pad, out bool ambiguous) =>
        {
            pad = online ? source : new Pad();
            ambiguous = several;
            return online;
        });
        shared.Triggers.Open();
        shared.Keys.Open();
        Require(binds == 1, "同一只手柄只绑定一次");
        var mixer = new InputMixer(shared.Triggers, shared.Keys);
        Require(mixer.Read(10, out var mixed, out bool ambiguous) && !ambiguous &&
            mixed.Throttle == 200 && mixed.Brake == 30 && mixed.Buttons == 0b101, "扳机与按键合成为同一份手柄快照");
        Require(shared.Reads == 1, "同一轮两个通道共用一次读取");
        mixer.Read(11, out _, out _);
        Require(shared.Reads == 2, "下一轮重新读取");
        online = false;
        Require(!mixer.Read(12, out mixed, out _) && mixed.Throttle == 0 && mixed.Brake == 0 && mixed.Buttons == 0,
            "手柄离线时送出空手柄");
        online = true;
        several = true;
        Require(mixer.Read(13, out _, out ambiguous) && ambiguous, "认出多个手柄时照旧上报");

        // 两个来源分开时：都在线才算在线，离线通道不送数值。
        var pedals = new FakePedals(new(true, false, 120, 0));
        var buttons = new FakeButtons(new(false, false, 0b11));
        var split = new InputMixer(pedals, buttons);
        Require(!split.Read(1, out mixed, out _) && mixed.Throttle == 0 && mixed.Buttons == 0,
            "任一通道离线即整体离线并清零");
        buttons.Reading = new(true, false, 0b11);
        Require(split.Read(2, out mixed, out _) && mixed.Throttle == 120 && mixed.Buttons == 0b11, "分开的来源照常合成");
        pedals.Reading = pedals.Reading with { Ambiguous = true };
        Require(split.Read(3, out _, out ambiguous) && ambiguous, "任一通道认出多个设备即上报");

        // 默认组合就是 V1.3.1 的 G7 Pro 全套；不认识的来源直接报错，不会静默换成别的。
        var (motion, defaults) = Channels.Create(null, wireless: true);
        Require(motion is G7ProMotionSource && motion.Name.Contains("2.4G") &&
            defaults.Pedals.Name == "XInput 手柄扳机" && defaults.Buttons.Name == "XInput 手柄按键", "默认通道为 G7 Pro 全套");
        motion.Dispose();
        bool rejected = false;
        try { Channels.Create(ChannelSetup.Default with { Steering = "unknown" }, true); }
        catch (UserIssue) { rejected = true; }
        Require(rejected, "未知转向来源被拒绝");
        proof.Add("通道：G7 Pro 体感、XInput 扳机、XInput 按键分为三个通道，合成为同一份手柄快照。同一手柄每轮只读一次，任一通道离线即整体离线并清零。");
    }
}
