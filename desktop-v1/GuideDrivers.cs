using System.ComponentModel;
using System.IO;
using Microsoft.Win32;

namespace G7Pro;

// Read-only: never runs the HidHide utility, starts a service or writes driver rules.
internal static class GuideDrivers
{
    internal enum State { Ready, Advice, Unavailable }
    internal sealed record Card(string Status, string Detail, State Tone, bool OfferDownload = false);

    internal static Card VJoy(string axes)
    {
        if (axes.StartsWith("●"))
        {
            string actual = axes[1..].Trim();
            return actual.EndsWith("键") && int.TryParse(actual.Split('·').Last().Trim().TrimEnd('键'), out int buttons) && buttons >= 14
                ? new("已就绪", $"设备 1 · {actual}", State.Ready)
                : new("需要配置", $"设备 1 · {actual}。请确认至少 14 键。", State.Advice);
        }
        return axes == "未安装 vJoy"
            ? new("未检测到", "装完后在 Configure vJoy 中启用设备 1、X / Y / Z 和至少 14 键。", State.Advice, true)
            : new("还未就绪", axes, State.Advice);
    }

    private static (bool Present, bool Complete) HidHideInstallation()
    {
        bool present = false, complete = true;
        // INF service registration also detects driver-only/manual installs.
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HidHide");
            present = service is not null;
        }
        catch { complete = false; }
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var cls = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
                using var msi = cls.OpenSubKey(@"Installer\Dependencies\NSS.Drivers.HidHide.x64");
                present |= msi?.GetValue("Version") is string { Length: > 0 };
            }
            catch { complete = false; }
        }
        return (present, complete);
    }

    internal static Card HidHideStatus()
    {
        var registration = HidHideInstallation();
        try
        {
            using var driver = HidHide.Open();
            var rules = driver.Read();
            if (!rules.Active || rules.Devices.Length == 0) return HidHideRules(rules, null, null);
            string main = Environment.ProcessPath;
            string motion = Path.Combine(AppContext.BaseDirectory, "G7Pro.Motion.exe");
            return HidHideRules(rules, TryNative(main), TryNative(motion));
        }
        catch (Exception error)
        {
            return HidHideFailure(registration.Present, registration.Complete,
                (error.InnerException as Win32Exception)?.NativeErrorCode);
        }
    }

    private static string TryNative(string path)
    {
        try { return string.IsNullOrEmpty(path) ? null : HidHide.NativePath(path); }
        catch { return null; }
    }

    internal static Card HidHideFailure(bool present, bool complete, int? error)
    {
        if (error is 32 or 33)
            return new("检测到 · 正被占用", "关掉 HidHide 设置窗口，再重新检测。", State.Advice);
        if (error is 2 or 3)
        {
            if (present) return new("检测到安装 · 驱动未响应", "若刚安装，请先按官方提示重启 Windows。", State.Advice);
            if (complete) return new("未检测到", "只有游戏同时响应真实手柄和虚拟方向盘时才需要。", State.Unavailable, true);
        }
        return new(present ? "检测到安装 · 规则未知" : "暂无法确认", "可用 HidHide 设置工具核对；不用因这条提示重复安装。", State.Advice);
    }

    internal static Card HidHideRules(HideRules rules, string main, string motion)
    {
        if (!rules.Active)
            return new("已安装 · 未开启隐藏", "没遇到重复输入，可以保持关闭。", State.Ready);
        if (rules.Devices.Length == 0)
            return new("已开启 · 未选隐藏设备", "没有隐藏设备，游戏仍可能读到真实手柄。", State.Advice);
        if (rules.KnownVJoyListed)
            return new("已开启 · vJoy 被列入隐藏名单",
                "游戏可能看不到方向盘。退出游戏，在 HidHide 的 Devices 中仅取消勾选 vJoy Device（虚拟方向盘），保留其他规则；回本页重新检测。软件不会自动改动。", State.Advice);
        bool? Allowed(string native) => native is null ? null :
            rules.Apps.Contains(native, StringComparer.OrdinalIgnoreCase) != rules.Inverse;
        bool? mainAllowed = Allowed(main), motionAllowed = Allowed(motion);
        if (mainAllowed == true && motionAllowed == true)
            return new("已开启 · 两个当前路径获准", "已核对 Pad2Wheel 和体感组件；是否仍抢输入须进游戏确认。", State.Ready);
        string Describe(bool? ok) => ok is true ? "获准" : ok is false ? "未获准" : "无法确认";
        return new("已开启 · 核对应用名单",
            $"当前 Pad2Wheel：{Describe(mainAllowed)}；体感组件：{Describe(motionAllowed)}。", State.Advice);
    }
}
