using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using G7Probe;

namespace G7Pro;

// FM2023-only, no writes, no acquisition, no driver restart. FFB is a possible
// enumeration clue from a community report, NOT a hardware guarantee.
internal static class Fm2023Compatibility
{
    internal enum Ffb { Unknown, Off, On }
    internal record State(bool DriverReady, int Status, Ffb Capability);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Enabled();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Match(out ushort dll,out ushort driver);
    // SDK declares BOOL __cdecl IsDeviceFfb(UINT rID): 32-bit result.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Query(uint id);

    internal static State Read()
    {
        try
        {
            nint module = DesktopVJoy.Instance.Module;
            T Get<T>(string name) where T:Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
            if(!Get<Enabled>("vJoyEnabled")() ||
               !Get<Match>("DriverMatch")(out ushort dll,out ushort driver) ||
                dll!=VJoy.SupportedApiVersion || driver!=VJoy.SupportedApiVersion)
                return new(false,-1,Ffb.Unknown);
            int status=Get<Query>("GetVJDStatus")(1);
            Ffb ffb=Ffb.Unknown;
            if((status is 0 or 1 or 2) && NativeLibrary.TryGetExport(module,"IsDeviceFfb",out nint export))
                ffb=Marshal.GetDelegateForFunctionPointer<Query>(export)(1) switch
                {0=>Ffb.Off,1=>Ffb.On,_=>Ffb.Unknown};
            return new(true,status,ffb);
        }
        catch { return new(false,-1,Ffb.Unknown); }
    }

    internal static string Stage(State s)
    {
        if(!s.DriverReady)return "先完成首页 vJoy 驱动自检（要求 2.2.2），再回来重新检测。当前未确认 FFB 能力。";
        if(s.Status==3)return "设备 1 不存在。请在安装指引创建缺少的设备，再回来重新检测。";
        if(s.Status is 2)return "设备 1 被其他进程占用。先关闭其他虚拟方向盘工具再检查；不要修改现有配置。";
        if(s.Status is not (0 or 1))return "设备 1 状态未知，先导出诊断；不要改 FFB 或其他设备。";
        return s.Capability switch
        {
            Ffb.Off=>"设备 1 的 FFB 能力关闭。如果游戏能看到方向盘，无需修改。若没有方向盘入口，见下方可选步骤。",
            Ffb.On=>"设备 1 的 FFB 能力已开启，无需修改。游戏是否接受仍须进入游戏测试。",
            _=>"设备 1 的 FFB 能力未读到；先按下方游戏步骤试，不建议盲改设备。"
        };
    }

    internal static bool OfferFfb(State s)=>s.DriverReady&&(s.Status is 0 or 1)&&s.Capability==Ffb.Off;

    internal static string Repair(State s)=>OfferFfb(s)
        ? "仅当游戏没有方向盘入口：退出游戏、停止 Pad2Wheel 体感和其他 vJoy 程序。打开 Windows 开始菜单 → Configure vJoy，选设备 1；先截图记下原配置，仅启用 FFB（如有 Effects，选择设备自己的效果），应用后重新检测。其他设备、轴、按键、POV 不动，不点 Reset All。若配置工具提示会重置其他设备或无法单独启用则取消。此能力不等于实体力反馈。"
        : "目前不需要或无法确认 FFB 修改。若仍没有方向盘入口，请导出诊断，不改赛车标记或其他设备。";

    internal static string GameSteps(GameProfile game)
    {
        string platform=game.Platform switch
        {
            GamePlatform.Steam=>"Steam：若 vJoy 无法绑定或出现重复输入，只到本游戏属性 → 控制器禁用 Steam 输入，再重开游戏。",
            GamePlatform.Xbox=>"Xbox App / 微软商店 PC：不需要 Steam Input。请确认选择 Xbox App 版的实际比赛程序。",
            _=>"先返回游戏配置选明确的 Steam 或 Xbox App PC 版本与对应比赛程序。"
        };
        string allowed=game.Allowed?"白名单已开启；":"先点本页「加入白名单」；";
        return platform+"\n"+allowed+"启动 Pad2Wheel 并回中。打开游戏、保持游戏前台（切回 Pad2Wheel 会暂停输出），进入「设置 → 输入」选择自定义方向盘布局。\n依次绑定体感转向 X、RT 油门 Y、LT 刹车 Z；若只换转向且游戏允许保留 Xbox 预设的其他绑定，优先仅换转向。若不允许混用，则在方向盘布局按原生 Xbox 语义逐项绑定并补齐游戏所有必填项，保存后实际试车。";
    }

    internal const string Classic = "经典 Xbox 驾驶键位（官方）：RT 油门、LT 刹车、A 手刹、B 升挡、X 降挡、LB 离合、Y 倒带、RB 切换视角。方向键保持快捷动作，View/菜单键保持原功能。仅供手动绑定参考，未证明双设备混合可用；不会改写安装资源或 FH4/FH5 文件。";
}

internal sealed partial class MainWindow
{
    internal Func<GameProfile,Window> VerifyFmHelpWindow {get;set;}
    private void OpenFm2023Help(GameProfile game)
    {
        if(verifying && VerifyFmHelpWindow!=null){VerifyFmHelpWindow(game).ShowDialog();return;}
        Fm2023HelpDialog(game,Fm2023Compatibility.Read).ShowDialog();
    }

    internal Window Fm2023HelpDialog(GameProfile game,Func<Fm2023Compatibility.State> inspect)
    {
        var dialog=Dialog("极限竞速 2023 · 方向盘准备",740,620);
        var body=(Canvas)dialog.Content;
        var status=Text("",15,strong:true);
        var repair=Text("",13,colors.Muted);
        void Refresh()
        {
            var s=inspect();
            status.Text=Fm2023Compatibility.Stage(s);
            repair.Text=Fm2023Compatibility.Repair(s);
        }
        Add(body,Text("01  本机设备检查 · 只读",17,strong:true),24,68,485,30);
        Add(body,status,24,104,692,56);
        var refresh=Action("重新检测",Refresh);
        Identify(refresh,"fm-recheck");
        Add(body,refresh,565,65,151,36);
        Add(body,repair,24,167,692,106);
        Identify(status,"fm-status");
        Identify(repair,"fm-repair");
        Add(body,new Border{Background=colors.Edge},24,280,692,1);
        Add(body,Text("02  游戏内绑定",17,strong:true),24,294,692,30);
        var steps=Text(Fm2023Compatibility.GameSteps(game),14);
        Identify(steps,"fm-game-steps");
        Add(body,steps,24,330,692,131);
        Add(body,Text(Fm2023Compatibility.Classic,13,colors.Muted),24,464,692,72);
        Add(body,Text("若按一次响应两次或图标反复跳动，返回游戏页查看防抢；没有方向盘入口不等于防抢。未成功请导出诊断（选择游戏和平台）。",12,colors.Muted),24,538,692,41);
        Add(body,Action("完成",dialog.Close,true),565,577,151,36);
        Refresh();
        return dialog;
    }
}
