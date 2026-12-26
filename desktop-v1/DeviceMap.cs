using G7Pro.Extensions;
using System.Text.Json.Serialization;

namespace G7Pro;

// Source endpoints, not claims about stable device identity. G7 motion comes from the
// service; XInput cannot distinguish a G7 from another model in the same slot.
[Flags]
internal enum Source { None = 0, G7 = 1, Pad = 2, Phone = 4, External = 8, Kp40Mapped = 16 }
internal enum Role { Steering, Pedals, Buttons, Dashboard, Auxiliary }

internal sealed record DeviceMap(
    [property: JsonRequired] int Version,
    [property: JsonRequired] Source Devices,
    [property: JsonRequired] Source Steering,
    [property: JsonRequired] Source Pedals,
    [property: JsonRequired] Source Buttons,
    [property: JsonRequired] Source Dashboard, Rack Rig = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string PadPlan = null)
{
    internal static readonly Source[] Supported = [Source.G7, Source.Pad, Source.Phone];
    internal static readonly Role[] Roles = Enum.GetValues<Role>();
    internal static readonly DeviceMap Empty = new(1, 0, 0, 0, 0, 0);
    internal static readonly DeviceMap Default = new(1, Source.G7 | Source.Pad, Source.G7, Source.Pad, Source.Pad, 0);
    // This explicit experiment is a temporary runtime plan, not a stored device scheme.
    internal static readonly DeviceMap Kp40Trial = new(1, Source.Kp40Mapped | Source.Pad, Source.Kp40Mapped, Source.Pad, Source.None, Source.None);
    internal bool IsKp40Trial => this == Kp40Trial;
    internal bool ContainsKp40Trial => Devices.HasFlag(Source.Kp40Mapped) || Steering==Source.Kp40Mapped;
    internal bool UsesPad => Pedals == Source.Pad || Buttons == Source.Pad || Hardware.Triggers;
    internal bool PhonePedals => Pedals == Source.Phone;
    internal bool PhoneButtons => Buttons == Source.Phone;
    internal bool UsesPhoneControls => PhonePedals || PhoneButtons;
    // Only the fully handheld plan gets its shorter physical travel. Registered
    // but unused peripherals do not count; an assigned external route does.
    internal bool PhoneHandheld => Steering == Source.Phone && PhonePedals && PhoneButtons && Hardware.Routes.Length == 0;
    internal bool UsesPhone => Steering == Source.Phone || Dashboard == Source.Phone || UsesPhoneControls;
    internal Rack Hardware => Rig ?? Rack.Empty;
    internal bool Valid => IsKp40Trial || (!UsesPhoneControls || Steering == Source.Phone) && (PadPlan is null or "g7" or "xbox") && (Version == 1 && Rig == null || Version == 2 && Rig != null) && Hardware.Valid(this) && (Devices & ~(Source.G7 | Source.Pad | Source.Phone)) == 0 &&
        Roles.All(role => this[role] == Source.None || this[role] == Source.External && role != Role.Dashboard || Has(this[role]) && Can(this[role], role));
    internal bool CanStart => Valid && Steering != Source.None;
    internal bool Has(Source s) => Supported.Contains(s) && Devices.HasFlag(s);
    internal static bool Can(Source s, Role role) => role switch
    {
        Role.Steering => s is Source.G7 or Source.Phone,
        Role.Pedals or Role.Buttons => s is Source.Pad or Source.Phone,
        Role.Dashboard => s == Source.Phone,
        _ => false
    };
    internal Source this[Role role] => role switch
    {
        Role.Steering => Steering, Role.Pedals => Pedals, Role.Buttons => Buttons, Role.Dashboard => Dashboard,
        Role.Auxiliary => Hardware.Routes.Any(r => r.Role == role) ? Source.External : Source.None,
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };
    internal DeviceMap Assign(Role role, Source s)
    {
        if (s != Source.None && (!Has(s) || !Can(s, role))) throw new InvalidOperationException("此设备无法提供这个通道。");
        if (s == Source.Phone && (role is Role.Pedals or Role.Buttons) && Steering != Source.Phone)
            throw new InvalidOperationException("手机触控需要先指定手机转向。");
        var clean = Hardware.Routes.Where(r => r.Role != role && !(role == Role.Pedals && r.Device == Binding.XInput)).ToArray();
        var map = Rig == null ? this : this with { Rig = Rig with { Routes = clean } };
        return role switch
        {
            Role.Steering => map.WithSteering(s), Role.Pedals => map with { Pedals = s },
            Role.Buttons => map with { Buttons = s }, Role.Dashboard => map with { Dashboard = s }, Role.Auxiliary => map,
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };
    }
    // Touch controls belong to the authenticated steering session. Leaving
    // that source removes its dependent controls (shown in draft comparison).
    private DeviceMap WithSteering(Source steering) => this with
    {
        Steering = steering,
        Pedals = steering != Source.Phone && PhonePedals ? Source.None : Pedals,
        Buttons = steering != Source.Phone && PhoneButtons ? Source.None : Buttons
    };

    internal DeviceMap Route(Role role, params Binding[] next)
    {
        if (role == Role.Dashboard || next.Length == 0 || next.Any(x => x.Role != role)) throw new InvalidOperationException();
        var map = this with { Version = 2, Rig = Hardware with { Routes = [..Hardware.Routes.Where(r => r.Role != role), ..next] } };
        return role switch
        {
            Role.Steering => map.WithSteering(Source.External),
            Role.Pedals => map with { Pedals = Source.External },
            Role.Buttons => map with { Buttons = Source.External },
            Role.Auxiliary => map,
            _ => throw new InvalidOperationException()
        };
    }
    internal DeviceMap Register(Port[] ports) => this with { Version = 2, Rig = Hardware with { Ports = ports } };
    internal DeviceMap Add(Source s)
    {
        if (!Supported.Contains(s) || Has(s)) throw new InvalidOperationException("设备已存在或不受支持。");
        return this with { Devices = Devices | s };
    }
    internal DeviceMap Remove(Source s)
    {
        if (!Has(s)) throw new InvalidOperationException("设备不存在。");
        var next = this with { Devices = Devices & ~s };
        foreach (var role in Roles.Where(r => this[r] == s)) next = next.Assign(role, Source.None);
        if (s == Source.Pad && next.Hardware.Triggers)
            next = next with { Rig = next.Rig with { Routes = next.Rig.Routes.Where(r => r.Device != Binding.XInput).ToArray() } };
        return next;
    }
    internal ChannelSetup Bind(PhoneInput phone)
    {
        if(IsKp40Trial) return new(ChannelSetup.Kp40MappedMotion,ChannelSetup.XInputTriggers,ChannelSetup.Off);
        if (!CanStart) throw new InvalidOperationException("请在「设备与通道」指定转向来源。");
        if (Steering == Source.Phone && phone == null) throw new InvalidOperationException("请先在首页连接手机。");
        if (Steering == Source.Phone && (phone.TouchPedals != PhonePedals || phone.TouchButtons != PhoneButtons))
            throw new InvalidOperationException("手机触控与当前配对权限不一致，请先关闭配对再连接。");
        return new(Steering == Source.Phone ? ChannelSetup.PhoneMotion : ChannelSetup.G7ProMotion,
            Pedals == Source.Pad ? ChannelSetup.XInputTriggers : PhonePedals ? ChannelSetup.PhoneTouchPedals : ChannelSetup.Off,
            Buttons == Source.Pad ? ChannelSetup.XInputButtons : PhoneButtons ? ChannelSetup.PhoneTouchButtons : ChannelSetup.Off,
            Dashboard == Source.Phone, Steering == Source.Phone ? phone : null, Hardware.Routes.Length == 0 ? null : Rig);
    }
}
