using G7Pro.Extensions;

namespace G7Pro;

// Stable vJoy slots. Neither the game guide nor an import gets to select hardware.
internal sealed record LogicalOutput(string Id, string Label, string Origin, bool Auxiliary = false)
{
    internal bool Assigned => Origin != null;
    internal string Display => Label + "  ·  " + (Origin ?? "未分配");
    internal string Value(Telemetry view) => !Assigned ? "停用" : !view.Running ? "未启动" :
        !view.Fresh ? "等待数据" : Id switch
        {
            "X" => view.Live ? view.SentTurn.ToString("+0.0%;-0.0%;0%") : view.MappedSteering ? (view.MappedPosition is double p?$"映射 {p:+0.0%;-0.0%;0%}":"等待映射") : $"{view.DisplayAngle:F1}°",
            "Y" => $"{view.Throttle / 255d:P0}",
            "Z" => $"{view.Brake / 255d:P0}",
            _ => (view.Buttons & (1u << (int.Parse(Id.AsSpan(1)) - 1))) != 0 ? "按下" : "松开"
        };

    private static readonly string[] Keys = ["A","B","X","Y","LB","RB","菜单","返回","左摇杆按下","右摇杆按下","十字键上","十字键下","十字键左","十字键右"];
    internal static LogicalOutput[] Table(DeviceMap map)
    {
        var result = new List<LogicalOutput>(17);
        string External(Role role, int number) => map.Hardware.Routes.FirstOrDefault(r => r.Role == role && r.Output == number) is { } b ?
            (b.Device == Binding.XInput ? "手柄" : b.Device) + " / " + b.Input + (b.Reverse ? " · 反向" : "") : null;
        result.Add(new("X", "X", map.Steering switch
        {
            Source.G7 => "手柄体感", Source.Kp40Mapped => "北通官方映射比例（实验）", Source.Phone => "手机体感", _ => External(Role.Steering, 0)
        }));
        result.Add(new("Y", "Y", map.Pedals == Source.Pad ? "手柄 RT" : map.PhonePedals ? "手机触屏油门" : External(Role.Pedals, 1)));
        result.Add(new("Z", "Z", map.Pedals == Source.Pad ? "手柄 LT" : map.PhonePedals ? "手机触屏刹车" : External(Role.Pedals, 2)));
        for (int i = 1; i <= Keys.Length; ++i)
        {
            var aux = External(Role.Auxiliary, i);
            string origin = map.Buttons == Source.Pad ? "手柄 " + Keys[i-1] : map.PhoneButtons ?
                i switch {1=>"手机手刹",2=>"手机升挡",3=>"手机降挡",7=>"手机暂停",_=>null} : External(Role.Buttons,i);
            result.Add(new("B" + i, "键 " + i, aux ?? origin, aux != null));
        }
        return result.ToArray();
    }
}

internal sealed record GuideRow(string Id, string Action, LogicalOutput Output)
{
    internal string Key => Id + ":" + Output.Id;
    internal static GuideRow[] Build(DeviceMap map, bool forza)
    {
        var outputs = LogicalOutput.Table(map).ToDictionary(o => o.Id);
        List<GuideRow> rows = [new("steer","转向",outputs["X"]), new("gas","油门",outputs["Y"]), new("brake","刹车",outputs["Z"])];
        if (map.PhoneButtons)
        {
            // Only advertise controls actually present in this mobile cockpit;
            // retain all old mappings, but let the player bind these known slots.
            rows.AddRange([new("handbrake","手刹",outputs["B1"]), new("up","升挡",outputs["B2"]),
                new("down","降挡",outputs["B3"]), new("pause","暂停",outputs["B7"])]);
            if (forza)
                rows.AddRange([new("camera","切换视角",outputs["B6"]), new("radio","下一个广播",outputs["B14"]),
                    new("rewind","倒转",outputs["B4"]), new("anna","启动 Anna",outputs["B12"])]);
        }
        else if (forza)
        {
            rows.AddRange([new("handbrake","手刹",outputs["B1"]), new("camera","切换视角",outputs["B6"]),
                new("radio","下一个广播",outputs["B14"]), new("start","启动",outputs["B3"]),
                new("rewind","倒转",outputs["B4"]), new("pause","暂停",outputs["B7"]), new("anna","启动 Anna",outputs["B12"]),
                new("up","升挡",outputs["B2"]), new("down","降挡",outputs["B3"])]);
        }
        return rows.ToArray();
    }
    internal bool Checked(GameProfile profile) => Output.Assigned && profile.CheckedActions?.Contains(Key) == true;
    internal GameProfile Mark(GameProfile profile, bool done)
    {
        var values = (profile.CheckedActions ?? []).ToHashSet(StringComparer.Ordinal);
        if (done && Output.Assigned) values.Add(Key); else values.Remove(Key);
        return profile with { CheckedActions = values.Order().ToArray() };
    }
}
