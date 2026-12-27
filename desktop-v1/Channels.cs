using G7Pro.Extensions;
using System.Diagnostics;
using System.IO;
using G7Probe;

namespace G7Pro;

// 多源输入的四个通道。转向、踏板、按键各自可以换来源，最后由 InputMixer 拼成一份手柄快照，
// 交给 DriveSession 做校准、断流保护和接通门槛。仪表盘只读状态，不参与输出，第 1 阶段接入。
// 默认仍为 G7 Pro 全套；手机仅在显式配对时启用。
internal sealed record ChannelSetup(
    string Steering = ChannelSetup.G7ProMotion,
    string Pedals = ChannelSetup.XInputTriggers,
    string Buttons = ChannelSetup.XInputButtons,
    bool Dashboard = false, PhoneInput Phone = null, Rack Rig = null, HomeInputTicket HomeInput = null, bool CheckedSavedRoles=false,long MappedEventEpoch=0)
{
    internal const string Off = "off";
    internal const string PhoneMotion = "phone-imu";
    internal const string G7ProMotion = "g7pro-imu";
    // Engine owns this separate normalized lane; never pass it to IMotionSource/Frame.
    internal const string Kp40MappedMotion = "kp40-official-mapped-trial";
    internal const string XInputTriggers = "xinput-triggers";
    internal const string XInputButtons = "xinput-buttons";
    internal const string PhoneTouchPedals = "phone-touch-pedals";
    internal const string PhoneTouchButtons = "phone-touch-buttons";
    internal bool UsesPhoneControls => Pedals == PhoneTouchPedals || Buttons == PhoneTouchButtons;
    internal bool PhoneHandheld => Steering == PhoneMotion && Pedals == PhoneTouchPedals && Buttons == PhoneTouchButtons &&
        (Rig == null || Rig.Routes.Length == 0);
    internal static readonly ChannelSetup Default = new();
}

// Legacy drive boundary: G7 and new physical six-axis adapters deliver Frame
// in the existing calibrated estimator scale. Phone uses its own cumulative
// angle path and absolute devices their position path in Engine. For NEW
// devices use PhysicalMotionAdapter; do not assume legacy/sensor count units.
internal interface IMotionSource : IDisposable
{
    string Name { get; }
    // 启动来源并等到第一份数据可读。取消或超时抛出异常；已启动的部分由 Dispose 清理。
    void Open(CancellationToken token);
    // 主循环每轮调用一次，告诉来源电脑端仍在读取。
    void Heartbeat(long now);
    // 约每 200 毫秒调用一次。来源报告故障时抛出 UserIssue。
    void Check();
    // 读出新到的样本。返回 false 表示数据积压或不连续，DriveSession 会回中。
    bool Drain(Action<Frame> consume);
}

internal readonly record struct PedalReading(bool Connected, bool Ambiguous, byte Throttle, byte Brake);
internal readonly record struct ButtonReading(bool Connected, bool Ambiguous, uint Buttons);

// 踏板源：油门和刹车，0–255。
internal interface IPedalSource
{
    string Name { get; }
    void Open();
    PedalReading Read(long now);
}

// 按键源：vJoy 的 14 个按键位。以后的震动反馈也挂在这个通道上。
internal interface IButtonSource
{
    string Name { get; }
    void Open();
    ButtonReading Read(long now);
}

// 合成层：每轮把踏板和按键两个通道读成一份 Pad。
// 两个通道都在线才算手柄在线；任一通道认出多个设备都按「多个手柄」处理。
// 离线通道的数值一律为 0，与 V1.3.1 读不到手柄时送出空手柄的做法一致。
internal sealed class InputMixer(IPedalSource pedals, IButtonSource buttons, ExtensionBus bus = null, XInputPad routed = null)
{
    internal ExtensionBus Bus => bus;
    internal int GripSlot => routed?.BoundSlot ?? -1;
    internal bool SelectedPadLost => routed?.SelectedLost == true;
    internal IPedalSource Pedals { get; } = pedals;
    internal IButtonSource Buttons { get; } = buttons;
    internal bool ExternalFailed { get; private set; }

    internal bool Read(long now, out Pad pad, out bool ambiguous)
    {
        PedalReading pedal = Pedals.Read(now);
        ButtonReading button = Buttons.Read(now);
        bool connected = pedal.Connected && button.Connected;
        ambiguous = pedal.Ambiguous || button.Ambiguous;
        pad = connected
            ? new Pad { Throttle = pedal.Throttle, Brake = pedal.Brake, Buttons = button.Buttons }
            : new Pad();
        ExternalFailed = false;
        if (!connected || ambiguous) bus?.Reset();
        else if (bus != null)
        {
            connected = bus.Apply(now, ref pad, ref ambiguous);
            ExternalFailed = !connected;
        }
        return connected;
    }
}

internal static class Channels
{
    // Only an explicitly disabled channel may contribute a constant neutral reading.
    private sealed class NoPedals : IPedalSource
    {
        public string Name => "油刹未启用";
        public void Open() { }
        public PedalReading Read(long now) => new(true, false, 0, 0);
    }
    private sealed class NoButtons : IButtonSource
    {
        public string Name => "按键未启用";
        public void Open() { }
        public ButtonReading Read(long now) => new(true, false, 0);
    }
    private sealed class TouchPedals(PhoneInput input) : IPedalSource
    {
        public string Name => "手机触控油刹";
        public void Open() { }
        public PedalReading Read(long now)
        {
            var (connected, pad) = input.ReadControls(now);
            return new(connected, false, pad.Throttle, pad.Brake);
        }
    }
    private sealed class TouchKeys(PhoneInput input) : IButtonSource
    {
        public string Name => "手机触控按键";
        public void Open() { }
        public ButtonReading Read(long now)
        {
            var (connected, pad) = input.ReadControls(now);
            return new(connected, false, pad.Buttons);
        }
    }
    internal static (IMotionSource Motion, InputMixer Mixer) Create(ChannelSetup setup, bool wireless, XInputPad testPad = null, Func<Port,LiveProvider> factory = null,
        CancellationToken openCancellation = default)
    {
        setup ??= ChannelSetup.Default;
        XInputPad pad = testPad;
        // Only the saved-plan flow sets this after fresh device proof and a successful
        // disk compare. The narrow single-preset gates below are unchanged.
        bool custom = setup.CheckedSavedRoles && setup.HomeInput!=null;
        bool externalSteers = setup.Rig?.Routes.Any(r=>r.Role==Role.Steering)==true;
        var g7 = setup.Steering == ChannelSetup.G7ProMotion && (setup.Rig is null || custom && !externalSteers)
            ? new G7ProMotionSource(wireless, openCancellation, setup.HomeInput) : null;
        if (setup.HomeInput is { Kind: HomeInputKind.G7 } && (g7 == null || !wireless ||
            !custom && (setup.Pedals != ChannelSetup.XInputTriggers || setup.Buttons != ChannelSetup.XInputButtons)))
            throw new UserIssue("所选 G7 Pro 与当前输入分配不一致。未启动。");
        if (setup.HomeInput is { Kind: HomeInputKind.G7PhonePad } mixed &&
            (mixed.Product != 0x1004 || mixed.Slot is < 0 or > 3 || !TargetIdentity.ValidFingerprint(mixed.Root) ||
            !wireless || !(setup.Steering==ChannelSetup.PhoneMotion || custom && externalSteers) || setup.Rig!=null && !custom ||
            (setup.Pedals != ChannelSetup.XInputTriggers && setup.Buttons != ChannelSetup.XInputButtons && !(custom && setup.Rig?.Triggers==true))))
            throw new UserIssue("所选 G7 Pro 油刹与手机转向的分配不一致。未启动。");
        if (setup.HomeInput is { Kind: HomeInputKind.Xbox } && setup.Steering != ChannelSetup.PhoneMotion && !(custom && externalSteers))
            throw new UserIssue("普通 Xbox 手柄仅可搭配手机作为油刹来源。未启动。");
        XInputPad SharedPad() => pad ??= new XInputPad(wireless ? g7 : null, setup.HomeInput);
        if (setup.UsesPhoneControls && (setup.Steering != ChannelSetup.PhoneMotion || externalSteers ||
            setup.Phone == null || setup.Phone.TouchPedals != (setup.Pedals == ChannelSetup.PhoneTouchPedals) ||
            setup.Phone.TouchButtons != (setup.Buttons == ChannelSetup.PhoneTouchButtons)))
            throw new UserIssue("手机触控与本次配对权限不一致，请关闭配对后重新连接。");

        IPedalSource pedals = setup.Pedals switch
        {
            ChannelSetup.Off => new NoPedals(),
            ChannelSetup.XInputTriggers => SharedPad().Triggers,
            ChannelSetup.PhoneTouchPedals => new TouchPedals(setup.Phone),
            _ => throw new UserIssue($"不认识的踏板来源：{setup.Pedals}。")
        };
        IButtonSource buttons = setup.Buttons switch
        {
            ChannelSetup.Off => new NoButtons(),
            ChannelSetup.XInputButtons => SharedPad().Keys,
            ChannelSetup.PhoneTouchButtons => new TouchKeys(setup.Phone),
            _ => throw new UserIssue($"不认识的按键来源：{setup.Buttons}。")
        };
        var bus = setup.Rig == null ? null : new ExtensionBus(setup.Rig, setup.Rig.Triggers ? SharedPad() : null, factory);
        IMotionSource motion = (IMotionSource)bus?.Steering ?? setup.Steering switch
        {
            ChannelSetup.PhoneMotion when setup.Phone != null => setup.Phone,
            ChannelSetup.G7ProMotion => g7 ?? new G7ProMotionSource(wireless),
            _ => throw new UserIssue($"不认识的转向来源：{setup.Steering}。")
        };
        return (motion, new InputMixer(pedals, buttons, bus, setup.Pedals == ChannelSetup.XInputTriggers || setup.Buttons == ChannelSetup.XInputButtons || setup.Rig?.Triggers == true ? pad : null));
    }
}

// 一只 XInput 手柄同时供踏板和按键两个通道。同一轮里两个通道共用一次读取，
// 保证扳机和按键来自同一时刻，也和 V1.3.1 每轮只读一次手柄相同。
internal sealed class XInputPad
{
    internal delegate bool Reader(out Pad pad, out bool ambiguous);
    private readonly Action bind;
    private readonly Reader read;
    private bool bound;
    private long readAt = long.MinValue;
    private bool connected, ambiguous;
    private Pad latest;

    internal XInputPad() : this(new Controller(), null, null) { }
    internal XInputPad(G7ProMotionSource g7, HomeInputTicket selected = null) : this(new Controller(), g7, selected) { }
    private XInputPad(Controller controller, G7ProMotionSource g7, HomeInputTicket selected)
        : this(controller.Bind, controller.Read, () => controller.BoundSlot, selected,
            ticket=>HomeInputScan.Read(CancellationToken.None, gameInput:false).Matches(ticket,forProbe:false))
    {
        this.g7 = g7;
    }
    private readonly G7ProMotionSource g7;
    private readonly HomeInputTicket selected;
    private readonly Func<int> slot;
    private readonly Func<HomeInputTicket,bool> stillSelected;
    private bool lost;
    internal bool SelectedLost => selected != null && lost;
    internal int BoundSlot => bound && !lost ? slot?.Invoke() ?? -1 : -1;

    internal XInputPad(Action bind, Reader read, Func<int> slot = null, HomeInputTicket selected = null,
        Func<HomeInputTicket,bool> stillSelected = null)
    {
        this.selected = selected;
        this.stillSelected = stillSelected;
        this.slot = slot;
        this.bind = bind;
        this.read = read;
        Triggers = new TriggerChannel(this);
        Keys = new KeyChannel(this);
    }

    internal IPedalSource Triggers { get; }
    internal IButtonSource Keys { get; }
    internal int Reads { get; private set; }

    private void Open()
    {
        if (bound) return;
        switch (selected?.Kind)
        {
            case HomeInputKind.G7 when selected.UsesGameInput && g7 != null:
                // A genuine, matched G7 receiver takes precedence. Xbox slots
                // cannot veto it or supply its throttle/brake.
                g7.OpenAlternatePad();
                break;
            case HomeInputKind.G7 when selected.Product == 0x1004:
            case HomeInputKind.G7PhonePad when selected.Product == 0x1004:
            case HomeInputKind.Xbox:
                if (stillSelected?.Invoke(selected) != true) throw new UserIssue("所选手柄已变更或不能安全区分。未启动。");
                bind();
                if (slot?.Invoke() != selected.Slot || stillSelected?.Invoke(selected) != true)
                    throw new UserIssue("所选手柄已变更或不能安全区分。未启动。");
                break;
            case null:
                BindInput(bind, g7 == null ? null : g7.OpenAlternatePad);
                break;
            default:
                throw new UserIssue("无法确认所选手柄。未启动。");
        }
        bound = true;
    }

    internal static void BindInput(Action primary, Action alternate)
    {
        try { primary(); }
        catch (XboxInputAbsent) when (alternate != null) { alternate(); }
    }

    private void Poll(long now)
    {
        if (now == readAt) return;
        readAt = now;
        bool alternate = g7 is { UsesAlternatePad: true };
        // An observed gap or ambiguous slot ends an explicit selection. A slot
        // later reused by another device is never proof of identity. Legacy
        // implicit XInput routing retains its previous recovery behavior.
        if (lost && (selected != null || alternate)) { connected = false; latest = default; }
        else if (alternate)
        {
            ambiguous = false;
            connected = g7.TryReadAlternatePad(out latest);
        }
        else connected = read(out latest, out ambiguous);
        if (!connected || ambiguous)
        {
            lost = true;
            if (selected != null || alternate) latest = default;
        }
        Reads++;
    }

    private sealed class TriggerChannel(XInputPad owner) : IPedalSource
    {
        public string Name => "XInput 手柄扳机";
        public void Open() => owner.Open();
        public PedalReading Read(long now)
        {
            owner.Poll(now);
            return new(owner.connected, owner.ambiguous, owner.latest.Throttle, owner.latest.Brake);
        }
    }

    private sealed class KeyChannel(XInputPad owner) : IButtonSource
    {
        public string Name => "XInput 手柄按键";
        public void Open() => owner.Open();
        public ButtonReading Read(long now)
        {
            owner.Poll(now);
            return new(owner.connected, owner.ambiguous, owner.latest.Buttons);
        }
    }
}

// G7 Pro 2.4G / 有线体感：由临时服务 G7Pro.Motion.exe 读取，经共享内存 motion.bin 送来。
internal sealed class G7ProMotionSource(bool wireless, CancellationToken openCancellation = default, HomeInputTicket selected = null) : IMotionSource
{
    private MotionStream stream;
    private G7GameInput alternatePad;
    private bool serviceTouched;

    internal bool UsesAlternatePad => alternatePad != null;
    internal ushort AlternateProduct => alternatePad?.ReceiverProduct ?? 0;
    internal void OpenAlternatePad()
    {
        if (selected != null && (!selected.UsesGameInput || !HomeInputScan.Read(openCancellation, gameInput:false,xinput:selected.Product==0x1004)
                .Matches(selected, forProbe:false)))
            throw new UserIssue("所选 G7 Pro 接收器已变化。未启动。");
        var pad = G7GameInput.Open(openCancellation,product:selected?.Product ?? 0x109C);
        if (selected != null && !string.Equals(pad.Fingerprint, selected.Root, StringComparison.Ordinal))
        {
            pad.Dispose();
            throw new UserIssue("按键和油刹并不属于所选的 G7 Pro 接收器。未启动。");
        }
        alternatePad = pad;
        Diagnostics.Write($"G7 2.4G GameInput identity verified (3537:{pad.ReceiverProduct:X4})");
    }
    internal bool TryReadAlternatePad(out Pad pad) => alternatePad.TryRead(out pad);

    public string Name => wireless ? "G7 Pro 陀螺仪（2.4G）" : "G7 Pro 陀螺仪（有线）";

    public void Open(CancellationToken token)
    {
        if (selected?.Kind == HomeInputKind.G7 &&
            !HomeInputScan.Read(token, gameInput: false, xinput: selected.Product == 0x1004 || !selected.UsesGameInput).Matches(selected, forProbe: false))
            throw new UserIssue("所选 G7 Pro 接收器已变化。未启动。");
        serviceTouched = true;
        Diagnostics.Write("starting motion service");
        string verifiedReceiver = alternatePad?.Fingerprint ?? selected?.Root;
        if (verifiedReceiver == null)
            ServiceAccess.Run("start", wireless ? "wireless" : "wired", Environment.ProcessId.ToString());
        else
        {
            ushort product = alternatePad?.ReceiverProduct ?? selected.Product;
            ServiceAccess.Run("start", "wireless", Environment.ProcessId.ToString(), product.ToString("X4"), verifiedReceiver);
        }
        string scratch = Path.Combine(Install.Root, MotionStream.FileName);
        var startup = Stopwatch.StartNew();
        while (!File.Exists(scratch))
        {
            Check();
            if (startup.ElapsedMilliseconds > 10000) throw new UserIssue("体感数据等待超时。");
            if (token.WaitHandle.WaitOne(15)) token.ThrowIfCancellationRequested();
        }
        while (stream is null)
        {
            try { stream = new MotionStream(false); }
            catch (IOException) when (startup.ElapsedMilliseconds < 10000)
            { if (token.WaitHandle.WaitOne(15)) token.ThrowIfCancellationRequested(); }
        }
        Diagnostics.Write("motion stream opened");
    }

    public void Heartbeat(long now) => stream.Beat(now);

    public void Check()
    {
        string reason = Path.Combine(Install.Root, "reason.txt");
        if (File.Exists(reason)) throw new UserIssue(File.ReadAllText(reason));
    }

    public bool Drain(Action<Frame> consume) => stream.Drain(consume);

    // 退出顺序的第二步：关闭共享内存，再移除临时服务。失败照常抛出，由 Engine.Shutdown 如实报告。
    public void Dispose()
    {
        try { stream?.Dispose(); }
        finally
        {
            stream = null;
            try { alternatePad?.Dispose(); }
            finally
            {
                alternatePad = null;
                if (serviceTouched)
                {
                    serviceTouched = false;
                    ServiceAccess.Run("remove");
                }
            }
        }
    }
}

