using G7Probe;
namespace G7Pro;

// The inventory answers “what is present”; a plan answers “which role uses it”.
// Never infer an independent Xbox from an unidentified G7 receiver or slot.
internal enum ConnectPlan { Saved, G7, PhoneG7, PhoneXbox, Phone, Custom, Unselected, PhoneFull, Kp40MappedExperiment }
internal static class ConnectionPlan
{
    internal static readonly ConnectPlan[] Presets = [ConnectPlan.G7, ConnectPlan.PhoneG7, ConnectPlan.PhoneXbox, ConnectPlan.Phone, ConnectPlan.PhoneFull];
    internal static string Title(ConnectPlan p) => p switch
    {
        ConnectPlan.Saved => "使用已保存的分配", ConnectPlan.G7 => "手柄体感驾驶",
        ConnectPlan.PhoneG7 => "手机转向 + 专用手柄油刹 / 按键", ConnectPlan.PhoneXbox => "手机转向 + XInput 油刹 / 按键",
        ConnectPlan.Kp40MappedExperiment => "北通鲲鹏40 · 官方映射实验",
        ConnectPlan.PhoneFull => "手机全控驾驶", ConnectPlan.Phone => "仅手机转向", ConnectPlan.Unselected => "尚未选择", _ => "自定义分配"
    };
    internal static DeviceMap Layout(ConnectPlan plan, DeviceMap saved, bool dashboard)
    {
        if (plan == ConnectPlan.Saved) return saved;
        if (plan == ConnectPlan.Unselected) return DeviceMap.Empty;
        if (plan == ConnectPlan.Kp40MappedExperiment) return DeviceMap.Kp40Trial;
        var map = plan switch
        {
            ConnectPlan.G7 => DeviceMap.Default,
            ConnectPlan.PhoneG7 or ConnectPlan.PhoneXbox => RoutingDraft.Preset(DeviceMap.Empty,Source.Phone,true),
            ConnectPlan.Phone => DeviceMap.Empty.Add(Source.Phone).Assign(Role.Steering,Source.Phone),
            ConnectPlan.PhoneFull => DeviceMap.Empty.Add(Source.Phone).Assign(Role.Steering,Source.Phone)
                .Assign(Role.Pedals,Source.Phone).Assign(Role.Buttons,Source.Phone),
            _ => throw new InvalidOperationException("自定义分配需要先在通道页保存。")
        };
        map=map with {PadPlan=plan switch { ConnectPlan.PhoneG7=>"g7", ConnectPlan.PhoneXbox=>"xbox", _=>null }};
        if (!dashboard) return map;
        return (map.Has(Source.Phone) ? map : map.Add(Source.Phone)).Assign(Role.Dashboard,Source.Phone);
    }

    internal static HomeInputTicket Resolve(ConnectPlan plan, DeviceMap map, HomeInputScan scan)
    {
        if (scan == null || map?.CanStart != true) return null;
        if(plan==ConnectPlan.Kp40MappedExperiment)
            return map.IsKp40Trial && scan.MappedProof is { Valid:true, Proof:Kp40Mapped.BindingProof.UniqueTopologyInference } proof
                ? new(HomeInputKind.Kp40Mapped,Product:0x5127,Slot:proof.Slot,MappedIdentity:proof,MappedReverse:scan.MappedReverse) : null;
        if(map.ContainsKp40Trial)return null;
        if (plan == ConnectPlan.PhoneG7) return scan.G7PhonePad();
        if (plan == ConnectPlan.PhoneXbox) return scan.Xbox();
        if (plan is ConnectPlan.Phone or ConnectPlan.PhoneFull) return new(HomeInputKind.Phone);
        if (plan == ConnectPlan.G7) return scan.G7();
        if (plan != ConnectPlan.Saved) return null;
        if(map.Steering==Source.G7) return scan.G7();
        if(map.UsesPad) // applies also to a saved external steering wheel / handbrake rack
            return map.PadPlan switch { "g7"=>scan.G7PhonePad(), "xbox"=>scan.Xbox(), _=>scan.G7PhonePad() ?? scan.Xbox() };
        if(map.Steering==Source.Phone) return new(HomeInputKind.Phone);
        return new(HomeInputKind.Configured);
    }

    internal static string Detail(DeviceMap map)
    {
        if(map.IsKp40Trial)return "北通鲲鹏40 · 官方映射比例 / 虚拟油刹 / 原物理按键 · 仅本次实验";
        string SourceText(Source src) => src switch { Source.G7 => "手柄体感", Source.Pad => map.PadPlan switch {"g7"=>"手柄（专用通道）","xbox"=>"XInput 手柄",_=>"手柄"}, Source.Phone => "手机",
            Source.External => "外设", _ => "未分配" };
        return "转向：" + SourceText(map.Steering) + "　油刹：" + (map.PhonePedals ? "手机触控" : SourceText(map.Pedals)) +
            (map.PhoneButtons ? "　按键：手机触控" : "") + (map.PhoneHandheld ? "　手持 ±90°满舵" : "") + (map.Dashboard == Source.Phone ? "　手机显示仪表" : "");
    }
}
