using G7Probe;
using System.Runtime.InteropServices;

namespace G7Pro;

internal enum HomeInputKind { G7, Xbox, Phone, Configured, G7PhonePad, G7EightK, Kp40Mapped }

// Only this process holds selection data; UAC relaunch reopens the selector.
internal sealed record HomeInputTicket(HomeInputKind Kind, string Root = null, ushort Product = 0, int Slot = -1, Kp40Mapped.Identity? MappedIdentity = null, bool MappedReverse=false)
{
    internal bool UsesGameInput => Kind==HomeInputKind.G7 && Slot==-1 && Product is 0x1004 or 0x109C;
}
internal sealed record HomeInputRow(HomeInputKind Kind, string Title, string Status, HomeInputTicket Ticket = null);
internal sealed record HomeReceiver(ushort Product, string Root);
internal sealed record HomeInputScan(HomeReceiver[] Receivers, int[] Slots, bool Complete, string ProvenGameInput,
    bool HasAnotherXbox, string Detail = "", GameInputProbeSummary GameInputProbe = null, InputFault ProbeFault = InputFault.None, bool XInputComplete = true, Kp40Mapped.Identity? MappedProof=null, bool MappedReverse=false, string MappedFailure="")
{
    internal static HomeInputScan Read(CancellationToken cancel, bool gameInput = true, bool xinput = true,
        Func<UserIssue, string> describeIssue = null)
    {
        var (receivers, other, valid) = HomeDeviceProbe.Receivers();
        int[] slots = [];
        bool xinputComplete = false;
        try { if (xinput) { slots = Enumerable.Range(0, 4).Where(i => Pad.ReadSlot((uint)i).HasValue).ToArray(); xinputComplete=true; } }
        catch (UserIssue) { } // A failed XInput query is NOT verified absence for the new 1004 fallback.
        string fingerprint = null, issue = "";
        GameInputProbeSummary summary = null;
        InputFault fault = InputFault.None;
        ushort product=ProbeProduct(receivers,slots,valid,xinputComplete);
        if (gameInput && product!=0)
        {
            try
            {
                using var target = G7GameInput.Open(cancel, report => summary = report, allowUnmapped:true,product:product);
                fingerprint = target.Fingerprint;
            }
            catch (UserIssue e) { fault = InputReport.Classify(e, InputPhase.ChannelBinding); issue = describeIssue?.Invoke(e) ?? e.Message; }
        }
        return new(receivers, slots, valid, fingerprint, other, issue, summary, fault,xinputComplete);
    }

    internal static ushort ProbeProduct(HomeReceiver[] receivers,int[] slots,bool complete,bool xinputComplete)
        => complete && receivers.Length==1 && (receivers[0].Product==0x109C ||
            receivers[0].Product==0x1004 && xinputComplete && slots.Length==0) ? receivers[0].Product : (ushort)0;

    internal bool GenericCaptureNeeded => GameInputProbe?.Endpoints.Any(e=>e.Result==GameInputEndpointResult.GenericCaptureRequired)==true;
    internal HomeInputRow[] Rows(bool phoneMotion, bool phoneDashboard, bool advanced, bool savedPhoneWithPad = false)
    {
        var rows = new List<HomeInputRow>();
        var g7 = G7();
        rows.Add(new(HomeInputKind.G7, Receivers.Length>0?"G7 Pro 候选输入":"手柄专用体感（未检测）",
            g7?.UsesGameInput == true ? GenericCaptureNeeded ? (g7.Product==0x1004?"已找到同接收器的兼容输入；首次启动需识别双扳机与按键。":"已找到兼容输入接口；首次启动需识别按键。") : "已找到 2.4G 接收器及可读输入接口。启动后检查体感。" :
            g7 != null ? "已找到 2.4G 接收器和单只手柄。启动后检查体感。" : G7Status(),
            g7));
        // A single generic XInput slot alone identifies no model. Do not claim it
        // is a separate Xbox when it could be a known G7's control interface.
        var xbox = Xbox();
        rows.Add(new(HomeInputKind.Xbox, "XInput 手柄",
            xbox != null ? "已读取手柄。可提供油门、刹车和按键，需要搭配手机转向。" :
            Slots.Length > 1 ? "找到多只手柄，不能安全区分这次要使用的扳机。" :
            HasAnotherXbox ? "已发现独立手柄设备，但尚未确认它独立的油刹输入。" :
            Slots.Length == 1 ? "找到手柄输入，但不能确认它是否与 G7 Pro 是同一只。" : "没有读取到独立手柄输入。",
            xbox));
        rows.Add(new(HomeInputKind.Phone, "手机",
            phoneMotion ? "已连接手机转向。启动后检查体感。" :
            phoneDashboard ? "目前仅连接仪表，不提供转向。" : "还没配对。可扫码作为转向。",
            new(HomeInputKind.Phone)));
        if (savedPhoneWithPad)
        {
            var mixed = G7PhonePad();
            rows.Add(new(HomeInputKind.G7PhonePad, "手机转向 + 专用手柄油刹 / 按键",
                mixed != null ? phoneMotion ? "手机已连接；按已保存的分配读取这只 G7 Pro。" : "保留已保存的 G7 Pro 油刹，先扫码连接手机。"
                : "未确认单只 1004 型 G7 Pro 手柄，不能开启混合模式。", mixed));
        }
        if (advanced)
            rows.Add(new(HomeInputKind.Configured, "现有外设分配", "继续使用已经分配的外设。", new(HomeInputKind.Configured)));
        return [..rows];
    }

    internal (HomeInputRow Row, string AutomationId)[] DetectedRows(bool phoneMotion, bool phoneDashboard, bool phoneConnected = false)
    {
        var rows = new List<(HomeInputRow Row, string AutomationId)>();
        var g7 = G7();
        if (Receivers.Length > 0)
        {
            var status = g7?.UsesGameInput == true ? GenericCaptureNeeded ? (g7.Product==0x1004?"已找到同接收器的兼容输入；首次启动需识别双扳机与按键。":"已找到兼容输入接口；首次启动需识别按键。") : "已找到可读输入接口；启动时检查体感。" :
                g7 != null ? "接收器与手柄已对应；启动时检查体感。" : G7Status();
            for (int i = 0; i < Receivers.Length; i++)
            {
                if (Receivers[i].Product == 0x10FC)
                {
                    rows.Add((new(HomeInputKind.G7EightK, "盖世小鸡 G7 Pro 天王星 8K", Receivers.Length==1 ? "检测到 10FC；点击进行体感兼容验证（不输出游戏）。" : "检测到多个 G7/8K 接收器；请先断开其他手柄再进行体感验证。", Receivers.Length==1 ? new(HomeInputKind.G7EightK, Receivers[i].Root, 0x10FC) : null), "device-found-G7EightK-"+i));
                    continue;
                }
                var title = g7 != null ? "盖世小鸡 G7 Pro" : Receivers.Length == 1
                    ? "G7 Pro 候选设备" : $"G7 Pro 候选设备 · 连接 {i + 1}";
                rows.Add((new(HomeInputKind.G7, title, status, g7),
                    Receivers.Length == 1 ? "device-found-G7" : $"device-found-G7-{i + 1}"));
            }
        }
        // The XInput index is not hardware identity. A proven 1004 ticket is
        // the only existing path that knows a particular slot is its own.
        var xbox = Xbox();
        foreach (var slot in Slots.Where(slot => g7?.Slot != slot).Distinct().Order())
        {
            var ticket = xbox?.Slot == slot ? xbox : null;
            var status = ticket != null ? "型号未确认；可用于油门、刹车和按键。" :
                "已读到输入；尚不能确认属于哪只手柄，未分配。";
            rows.Add((new(HomeInputKind.Xbox, DeviceDisplayName.XInput(slot), status, ticket),
                ticket != null ? "device-found-Xbox" : $"device-found-Xbox-slot-{slot + 1}"));
        }
        if (HasAnotherXbox && Slots.Length == 0)
            rows.Add((new(HomeInputKind.Xbox, "手柄设备 · 未读取输入", "Windows 已发现设备，尚未读到油门、刹车或按键。"), "device-found-Xbox"));
        if (phoneMotion || phoneDashboard || phoneConnected)
            rows.Add((new(HomeInputKind.Phone, "手机", phoneMotion ? "已连接手机转向。启动后检查体感。" :
                phoneDashboard ? "目前仅连接仪表，不提供转向。" : "手机已连接，尚未读到转向。", new(HomeInputKind.Phone)), "device-found-Phone"));
        return [..rows];
    }

    internal HomeInputTicket G7()
    {
        if (!Complete || Receivers.Length != 1) return null;
        var only = Receivers[0];
        if (only.Product == 0x109C && string.Equals(ProvenGameInput, only.Root, StringComparison.Ordinal))
            return new(HomeInputKind.G7, only.Root, only.Product);
        // Preserve the released 1004 path ONLY under its unambiguous original
        // input condition. No inference that an arbitrary sole slot is GameInput.
        if (only.Product == 0x1004 && Slots.Length == 1 && !HasAnotherXbox)
            return new(HomeInputKind.G7, only.Root, only.Product, Slots[0]);
        if (only.Product == 0x1004 && XInputComplete && Slots.Length == 0 &&
            string.Equals(ProvenGameInput,only.Root,StringComparison.Ordinal))
            return new(HomeInputKind.G7,only.Root,only.Product);
        return null;
    }

    // Phone owns steering; this ticket covers only the same explicitly checked
    // 1004 XInput endpoint for saved pedals/keys, not any 109C or generic slot.
    internal HomeInputTicket G7PhonePad() => G7() is { Product: 0x1004, Slot: >=0 and <=3 } verified
        ? verified with { Kind = HomeInputKind.G7PhonePad } : null;

    internal HomeInputTicket Xbox() => Complete && Slots.Length == 1 && Receivers.Length == 0
        ? new(HomeInputKind.Xbox, Slot: Slots[0]) : null;

    private string G7Status() => !Complete ? "暂时无法确认连接。请重新检测。" :
        Receivers.Length > 1 ? "检测到多个 G7/8K 接收器或连接正在切换，请先断开本次不用的手柄。" :
        Receivers.Length == 0 ? "Windows 尚未发现 G7 Pro 连接。" :
        Receivers[0].Product == 0x1003 ? "检测到有线设备；这轮首页连接先覆盖 2.4G。" :
        Receivers[0].Product == 0x6701 || Receivers[0].Product == 0x6700 ? "已发现 G7 Pro 的 HID 接口，当前不能读取方向盘体感。" :
        Receivers[0].Product == 0x1004 && (Slots.Length > 1 || HasAnotherXbox) ? "已找到 G7 Pro，但不能确认多只手柄中哪只提供油刹。" :
        Receivers[0].Product == 0x1004 ? Detail.Length>0 ? Detail : "已找到接收器，尚未读取到手柄扳机。" :
        "已找到接收器，但未确认它的按键和油刹。";

    internal HomeInputTicket ResumePhoneSelection(HomeInputTicket expected, bool phoneMotion) =>
        phoneMotion ? expected?.Kind switch
        {
            HomeInputKind.Phone => new(HomeInputKind.Phone),
            HomeInputKind.Xbox when Matches(expected) => Xbox(),
            HomeInputKind.G7PhonePad when Matches(expected) => G7PhonePad(),
            _ => null
        } : null;

    internal bool Matches(HomeInputTicket expected, bool forProbe = true) => expected?.Kind switch
    {
        HomeInputKind.G7 when !forProbe && expected.UsesGameInput =>
            Complete && Receivers.Length == 1 && Receivers[0] == new HomeReceiver(expected.Product, expected.Root) &&
                (expected.Product!=0x1004 || XInputComplete && Slots.Length==0),
        HomeInputKind.G7 => G7() == expected,
        HomeInputKind.Xbox => Xbox() == expected,
        HomeInputKind.G7PhonePad => G7PhonePad() == expected,
        _ => false
    };
}

internal static unsafe class HomeDeviceProbe
{
    internal static (HomeReceiver[] Receivers, bool OtherXbox, bool Valid) Receivers()
    {
        const uint present = 0x101; // present rows by USB enumerator, not registry history
        const string usb = "USB";
        string[] ids = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (CM_Get_Device_ID_List_SizeW(out uint chars, usb, present) != 0 || chars is < 2 or > 262144)
                continue;
            var data = new char[chars];
            fixed (char* p = data)
                if (CM_Get_Device_ID_ListW(usb, p, chars, present) != 0) continue;
            ids = new string(data).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            break;
        }
        if (ids == null) return ([], false, false);
        var roots = new HashSet<HomeReceiver>();
        bool other = false;
        foreach (string id in ids)
        {
            foreach (ushort p in new ushort[] { 0x1003, 0x1004, 0x109C, 0x6700, 0x6701, 0x10FC })
            {
                if (TargetIdentity.OwnPhysicalDevice(id, p)) roots.Add(new(p, TargetIdentity.Fingerprint(id)));
                else if ((p is 0x6700 or 0x6701) &&
                         id.StartsWith(TargetIdentity.HardwareId(p) + @"&MI_00\", StringComparison.OrdinalIgnoreCase) &&
                         !ids.Any(root => TargetIdentity.OwnPhysicalDevice(root, p)))
                    roots.Add(new(p, TargetIdentity.Fingerprint(id)));
            }
            // Only as an additional veto for the legacy 1004 path: never used to
            // prove ownership by name or to route pedal input. USB gaming service
            // excludes Microsoft mice/keyboards. Bluetooth/other vendors can still
            // be caught by multiple live XInput slots.
            if (id.StartsWith(@"USB\VID_045E&PID_", StringComparison.OrdinalIgnoreCase) &&
                CM_Locate_DevNodeW(out uint node, id, 0) == 0 && IsGamingNode(node))
                other = true;
        }
        return (roots.OrderBy(r => r.Product).ThenBy(r => r.Root, StringComparer.Ordinal).ToArray(), other, true);
    }

    private static bool IsGamingNode(uint node)
    {
        byte[] value = new byte[256];
        uint bytes = (uint)value.Length;
        if (CM_Get_DevNode_Registry_PropertyW(node, 5, out uint kind, value, ref bytes, 0) != 0 ||
            kind != 1 || bytes < 2 || bytes > value.Length) return false;
        var service = System.Text.Encoding.Unicode.GetString(value, 0, (int)bytes).TrimEnd('\0');
        return service.Equals("dc1-controller", StringComparison.OrdinalIgnoreCase) ||
            service.Equals("xusb22", StringComparison.OrdinalIgnoreCase) ||
            service.Equals("xusb21", StringComparison.OrdinalIgnoreCase) ||
            service.Equals("xboxgip", StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, char* list, uint size, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type,
        [Out] byte[] value, ref uint size, uint flags);
}
