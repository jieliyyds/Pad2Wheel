using G7Pro.Extensions;

namespace G7Pro;

// Both presentations edit immutable copies. The engine only ever sees Profiles.Devices.
// Incomplete pedal pairs are legal on the workbench, never in the persisted configuration.
internal sealed class RoutingDraft(DeviceMap baseline)
{
    private readonly Stack<DeviceMap> history = new();
    private readonly Stack<DeviceMap> forward = new();
    internal bool CanRedo => forward.Count > 0;
    internal DeviceMap Original { get; } = baseline;
    internal DeviceMap Value { get; private set; } = baseline;
    internal bool Diagram { get; set; }
    internal bool CanUndo => history.Count != 0;
    // History is not the same thing as an unapplied change. Reconnecting the
    // original cable should clear "unsaved" without discarding the user's undo.
    private static bool Equivalent(DeviceMap a, DeviceMap b) =>
        ReferenceEquals(a, b) || a.Devices == b.Devices && a.Steering == b.Steering &&
        a.Pedals == b.Pedals && a.Buttons == b.Buttons && a.Dashboard == b.Dashboard &&
        a.Hardware.Ports.SequenceEqual(b.Hardware.Ports) &&
        a.Hardware.Routes.Length == b.Hardware.Routes.Length &&
        a.Hardware.Routes.All(b.Hardware.Routes.Contains);

    internal bool Dirty => !ReferenceEquals(Value, Original);
    private void Use(DeviceMap next) => Value = Equivalent(next, Original) ? Original : next;
    internal void Reset() { Value = Original; history.Clear(); forward.Clear(); }
    internal void Undo() { if (history.TryPop(out var previous)) { forward.Push(Value); Use(previous); } }

    internal void Redo() { if (forward.TryPop(out var next)) { history.Push(Value); Use(next); } }

    internal void Stage(DeviceMap next)
    {
        if (ReferenceEquals(next, Value)) return;
        if (!next.Valid)
        {
            // Allow exactly one missing pedal, but not an invalid descriptor, cross-channel
            // duplicate, illegal range, duplicate output or unsupported input.
            var pair = next.Hardware.Routes.Where(r => r.Role == Role.Pedals).ToArray();
            if (pair.Length != 1 || next.Pedals != Source.External || !PartialValid(next, pair[0]))
                throw new InvalidOperationException("分配冲突：每个输入只能用一次，主按键与辅助不能重复分配外设键。请检查设备、行程及阈值。");
        }
        if (Equivalent(next, Value)) return;
        forward.Clear();
        history.Push(Value);
        Use(next);
    }

    private static bool PartialValid(DeviceMap next, Binding pedal)
    {
        // Validate the actual binding against the same Rack rules, substituting a
        // temporary axis role for the missing pair. Never persist a dummy binding.
        var other = next.Hardware.Routes.Where(r => r.Role != Role.Pedals).ToArray();
        if (other.Any(r => r.Device == pedal.Device && r.Input == pedal.Input) || pedal.Output is not (1 or 2)) return false;
        var rest = next.Assign(Role.Pedals, Source.None);
        var probe = next.Route(Role.Steering, pedal with { Role = Role.Steering, Output = 0 }).Assign(Role.Pedals, Source.None);
        return rest.Valid && probe.Valid;
    }

    private DeviceMap inspected;
    private string issue;
    internal string Error
    {
        get
        {
            if (!ReferenceEquals(inspected, Value))
            {
                inspected = Value;
                issue = Value.Valid ? null : "请补齐油门和刹车两条线，或取消整个踏板分配。";
            }
            return issue;
        }
    }
    internal void Commit(Profiles profiles, bool locked)
    {
        if (locked || !ReferenceEquals(profiles.Devices, Original))
            throw new InvalidOperationException("运行中或原配置已改变，不能保存。请停止、关闭配对后再编辑。");
        if (Error != null) throw new InvalidOperationException(Error);
        profiles.SaveDevices(Value);
    }

    internal sealed record Pin(Source Kind, string Device = "", string Input = "", bool Axis = false)
    {
        // An external axis/key is an exclusive physical input. Built-in gamepad
        // and phone endpoints may fan out according to the transport contract.
        internal bool Available(DeviceMap map, Role role, int slot)
        {
            if (!Supports(map, role)) return false;
            if (Kind != Source.External) return true;
            var existing = map.Hardware.Routes.FirstOrDefault(r => r.Device == Device && r.Input == Input);
            return existing == null || (existing.Role == role && (slot == 0 || existing.Output == slot));
        }

        internal bool Supports(DeviceMap map, Role role)
        {
            if (Kind != Source.External) return map.Has(Kind) && DeviceMap.Can(Kind, role) &&
                (Kind != Source.Direwolf4 || role == Role.Steering || map.Steering == Source.Direwolf4);
            if (role == Role.Dashboard) return false;
            if (Device == Binding.XInput)
                return role == Role.Auxiliary && Axis && Input is "LT" or "RT" && map.Has(Source.Pad) && map.Pedals == Source.External;
            var d = map.Hardware.Ports.FirstOrDefault(p => p.Identity?.Id == Device)?.Identity;
            return d != null && (Axis ? d.Axes.Any(a => a.Key == Input) : (role is Role.Buttons or Role.Auxiliary) && d.Buttons.Contains(Input));
        }
    }

    internal static IEnumerable<Pin> Pins(DeviceMap map)
    {
        foreach (var source in DeviceMap.Supported.Where(map.Has)) yield return new(source);
        if (map.Has(Source.Pad) && map.Pedals == Source.External)
            foreach (var key in new[] { "LT", "RT" }) yield return new(Source.External, Binding.XInput, key, true);
        foreach (var d in map.Hardware.Ports.Select(p => p.Identity).OfType<Descriptor>())
        {
            foreach (var axis in d.Axes) yield return new(Source.External, d.Id, axis.Key, true);
            foreach (var key in d.Buttons) yield return new(Source.External, d.Id, key);
        }
    }

    // Visual capability grouping only; source identities and socket origins are independent.
    internal static bool GroupController(DeviceMap map) => map.Has(Source.G7) && map.Has(Source.Pad);
    internal static int ControllerCardHeight(DeviceMap map) => map.Pedals == Source.External ? 174 : 138;
    // The diagram is a projection, not a second collection of editable topology.
    internal sealed record Destination(Role Role, int Slot, string Label)
    {
        internal bool IsOutput => Role != Role.Dashboard;
        internal IEnumerable<Binding> Bindings(DeviceMap value) => value.Hardware.Routes
            .Where(b => b.Role == Role && (Slot == 0 || b.Output == Slot));
        internal bool Changed(DeviceMap from, DeviceMap to)
        {
            if (ReferenceEquals(from, to)) return false;
            // Throttle and brake are independent sockets. During a partial edit an
            // external pair can exist without a binding on this particular socket.
            Source At(DeviceMap map) => Slot != 0 && map[Role] == Source.External && !Bindings(map).Any()
                ? Source.None : map[Role];
            return At(from) != At(to) || !Bindings(from).OrderBy(b => b.Output).SequenceEqual(Bindings(to).OrderBy(b => b.Output));
        }
        internal string[] Origins(DeviceMap value)
        {
            if (value[Role] == Source.None) return [];
            return value[Role] == Source.External ? Bindings(value).Select(b => b.Device == Binding.XInput ? "@Pad" : b.Device).Distinct().ToArray() :
                ["@" + value[Role]];
        }
    }
    internal static readonly Destination[] Sockets = [
        new(Role.Steering,0,"转向"),new(Role.Pedals,1,"油门"),new(Role.Pedals,2,"刹车"),
        new(Role.Buttons,0,"主按键"),new(Role.Auxiliary,0,"换挡与辅助"),new(Role.Dashboard,0,"手机仪表盘")];

    internal static string[] Replaced(DeviceMap from, DeviceMap to)
    {
        var after = LogicalOutput.Table(to);
        return LogicalOutput.Table(from).Select((old, i) => (old, now: after[i]))
            .Where(pair => pair.old.Assigned && pair.old != pair.now)
            .Select(pair => pair.old.Label + "  " + pair.old.Origin + " → " + (pair.now.Origin ?? "未分配")).ToArray();
    }

    internal static DeviceMap Preset(DeviceMap map, Source steering, bool controller)
    {
        if (steering is not (Source.Phone or Source.G7 or Source.Direwolf4)) throw new InvalidOperationException("未知转向预设。");
        var next = (map.Has(steering) ? map : map.Add(steering)).Assign(Role.Steering, steering);
        if (controller && steering == Source.Direwolf4) return next.Assign(Role.Pedals, steering).Assign(Role.Buttons, steering);
        if (controller)
        {
            if (!next.Has(Source.Pad)) next = next.Add(Source.Pad);
            return next.Assign(Role.Pedals, Source.Pad).Assign(Role.Buttons, Source.Pad);
        }
        if (next.Pedals != Source.External) throw new InvalidOperationException("请先分配外设踏板。");
        // Preserve the registered pad and unrelated hardware, but remove its dependencies.
        if (next.Buttons == Source.Pad) next = next.Assign(Role.Buttons, Source.None);
        if (next.Hardware.Triggers)
            next = next with { Rig = next.Rig with { Routes = next.Rig.Routes.Where(r => r.Device != Binding.XInput).ToArray() } };
        return next;
    }

    internal DeviceMap Connect(Pin pin, Role role, int output = 0)
    {
        if (!pin.Supports(Value, role)) throw new InvalidOperationException("这个输入与所选通道不兼容。");
        if (!pin.Available(Value, role, output)) throw new InvalidOperationException("这个输入已分配。先断开旧线，再连接到新用途。");
        if (pin.Kind != Source.External)
            return Value[role] == pin.Kind ? Value : Value.Assign(role, pin.Kind);
        var old = Value.Hardware.Routes.FirstOrDefault(b => b.Role == role && b.Output == output);
        if (old?.Device == pin.Device && old.Input == pin.Input) return Value;
        // Undoing a connection by hand should not silently zero a previously
        // calibrated range. Only carry data across the same port identity and usage.
        var prior = Original.Hardware.Routes.FirstOrDefault(b => b.Role == role && b.Output == output &&
            b.Device == pin.Device && b.Input == pin.Input);
        bool samePort = Original.Hardware.Ports.Any(p => p.Identity?.Id == pin.Device && Value.Hardware.Ports.Contains(p));
        return Replace(prior != null && (samePort || pin.Device == Binding.XInput) ? prior : new Binding(role, pin.Device, pin.Input, output));
    }

    internal DeviceMap Replace(Binding binding)
    {
        var others = Value.Hardware.Routes.Where(b => b.Role == binding.Role && b.Output != binding.Output);
        return Value.Route(binding.Role, [.. others, binding]);
    }

    internal DeviceMap Unwire(Role role, int output)
    {
        var rest = Value.Hardware.Routes.Where(b => b.Role == role && b.Output != output).ToArray();
        return rest.Length == 0 ? Value.Assign(role, Source.None) : Value.Route(role, rest);
    }

    // Include secondary changes such as losing LT/RT mappings and shadowed XInput keys.
    internal static IEnumerable<string> Changes(DeviceMap from, DeviceMap to)
    {
        var before = LogicalOutput.Table(from);
        var after = LogicalOutput.Table(to);
        for (int i = 0; i < before.Length; i++)
            if (before[i] != after[i])
                yield return before[i].Label + "  ·  " + (before[i].Origin ?? "未分配") + "  →  " + (after[i].Origin ?? "未分配") +
                    (after[i].Auxiliary ? "（辅助优先）" : "");
        if (from.Dashboard != to.Dashboard) yield return "手机仪表盘  →  " + (to.Dashboard == Source.Phone ? "手机" : "关闭");
        foreach (var r in to.Hardware.Routes.Where(r => !from.Hardware.Routes.Contains(r)))
            if (from.Hardware.Routes.Any(b => b.Role == r.Role && b.Output == r.Output && b.Device == r.Device && b.Input == r.Input))
                yield return r.Device + " / " + r.Input + "  ·  " + (r.Reverse ? "反向" : "正向") +
                    (r.Role == Role.Steering ? $"  {r.Degrees}°" : r.Role is Role.Buttons or Role.Auxiliary ? $"  按下 {r.Press:P0} / 释放 {r.Release:P0}" : "");
        if (to.Buttons == Source.Pad && to[Role.Auxiliary] != Source.None)
            yield return "辅助优先于同号手柄按键：" + string.Join("、", after.Where(a => a.Auxiliary).Select(a => a.Label));
        if (!to.CanStart) yield return "未分配转向，暂不能启动。";
    }
    internal static (string Label, string Tone) State(DeviceMap map, Role role, Telemetry s, bool paired, bool wasPaired, bool listening = false)
    {
        if (map[role] == Source.None)
            return role == Role.Steering ? ("缺少转向", "bad") : ("可选", "");
        if (map[role] == Source.Phone)
        {
            if (role == Role.Dashboard)
                return paired ? ("已连接", "good") : wasPaired ? ("已断开", "warn") :
                    listening ? ("等待扫码", "") : ("未开启", "");
            if (!paired) return wasPaired ? ("已断连", "warn") : ("待配对", "");
            if (!s.Running) return ("已配对", "");
            return s.MotionReady || s.Fresh ? ("数据正常", "good") : ("等待数据", "warn");
        }
        if (!s.Running) return ("已分配", "");
        if (map[role] == Source.External && s.ExternalIssue != null) return ("检查外设", "warn");
        if (map[role] == Source.Pad || role == Role.Auxiliary && map.Hardware.Triggers)
        {
            if (s.Ambiguous) return ("手柄冲突", "bad");
            if (!s.PadReady && !s.Fresh) return ("等待手柄", "warn");
        }
        if (role == Role.Steering && !s.MotionReady && !s.Fresh) return ("等待数据", "warn");
        return s.Fresh ? ("数据正常", "good") : ("等待就绪", "");
    }
}
