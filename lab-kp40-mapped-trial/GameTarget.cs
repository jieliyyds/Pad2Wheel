using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Kp40Mapped.Trial;

// Only exact process names from the unchanged v1.3.4 catalogue. A user
// selects one already-running process; never broad foreground authorization.
internal static class GameWhitelist
{
    internal static readonly HashSet<string> Names=new(StringComparer.OrdinalIgnoreCase) {
        "ac2-win64-shipping.exe",
        "acc.exe",
        "acs.exe",
        "acs_x86.exe",
        "ams2.exe",
        "ams2avx.exe",
        "amtrucks.exe",
        "assettocorsa.exe",
        "assettocorsaevo.exe",
        "beamng.drive.x64.exe",
        "carx drift racing online 2.exe",
        "carx street.exe",
        "dirt4.exe",
        "dirt5.exe",
        "dirtrally2.exe",
        "drift racing online.exe",
        "drt.exe",
        "eurotrucks2.exe",
        "f1_2020.exe",
        "f1_2020_dx12.exe",
        "f1_2021_dx12.exe",
        "f1_22.exe",
        "f1_23.exe",
        "f1_24.exe",
        "f1_25.exe",
        "forza_steamworks_release_final.exe",
        "forzahorizon4.exe",
        "forzahorizon5.exe",
        "forzahorizon6.exe",
        "gridlegends.exe",
        "iracingsim64dx11.exe",
        "le mans ultimate.exe",
        "needforspeedheat.exe",
        "needforspeedpayback.exe",
        "needforspeedunbound.exe",
        "nfs11.exe",
        "nfs11remastered.exe",
        "nfs13.exe",
        "nfs14.exe",
        "nfs14_x86.exe",
        "nfs16.exe",
        "pcars2.exe",
        "rfactor2.exe",
        "rrre64.exe",
        "shift.exe",
        "shift2u.exe",
        "wrc.exe",
        "wrc10.exe",
        "wrc9.exe",
        "wrcg.exe"
    };
}
internal sealed record GameTarget(int Pid,string FullPath,long Created,string Title)
{
    internal string Key=>Pid+":"+Created+":"+FullPath.ToUpperInvariant();
    public override string ToString()=>Title+"  ·  "+Path.GetFileName(FullPath);
    internal bool Whitelisted=>Pid>0&&Created>0&&GameWhitelist.Names.Contains(Path.GetFileName(FullPath));
}
internal sealed record ForegroundLease(nint Hwnd,int Pid,long At,ForegroundProof Proof)
{
    internal static ForegroundLease None=>new(0,0,-1,new("",false));
}
internal static class ForegroundWindows
{
    [DllImport("user32.dll",ExactSpelling=true)]
    internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll",ExactSpelling=true)]
    internal static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetClassNameW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int ClassName(nint hwnd,StringBuilder value,int count);
    // These windows may be traversed while switching to the selected game.
    // This only preserves an unarmed, output-free pending authorization.
    internal static bool IsShellTransition()
    {
        var value=new StringBuilder(256);nint hwnd=GetForegroundWindow();
        return hwnd!=0&&ClassName(hwnd,value,value.Capacity)>0&&
          value.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "MultitaskingViewFrame" or "TaskSwitcherWnd";
    }
    internal static GameTarget[] Running()
    {
        List<GameTarget> result=[];
        foreach(var process in Process.GetProcesses())
        using(process)
        {
            try
            {
                if(!GameWhitelist.Names.Contains(process.ProcessName+".exe")||process.MainWindowHandle==0)continue;
                string? path=process.MainModule?.FileName;
                if(path==null||!Path.IsPathFullyQualified(path)||!GameWhitelist.Names.Contains(Path.GetFileName(path)))continue;
                result.Add(new(process.Id,Path.GetFullPath(path),process.StartTime.ToUniversalTime().Ticks,process.MainWindowTitle));
            }
            catch{}
        }
        return result.OrderBy(x=>x.Title).ToArray();
    }
    internal static ForegroundLease Observe(GameTarget target)
    {
        nint hwnd=GetForegroundWindow();if(hwnd==0||GetWindowThreadProcessId(hwnd,out uint pid)==0||pid!=target.Pid)return ForegroundLease.None;
        try
        {
            using var process=Process.GetProcessById((int)pid);
            string? full=process.MainModule?.FileName;
            if(full==null||process.StartTime.ToUniversalTime().Ticks!=target.Created||
                !Path.GetFullPath(full).Equals(target.FullPath,StringComparison.OrdinalIgnoreCase)||!target.Whitelisted)
                return ForegroundLease.None;
            if(GetForegroundWindow()!=hwnd||GetWindowThreadProcessId(hwnd,out uint current)==0||current!=pid)return ForegroundLease.None;
            return new(hwnd,(int)pid,WindowsReadOnly.Now,new(target.Key,true));
        }
        catch{return ForegroundLease.None;}
    }
    // Used by output thread, never opens or enumerates processes. A current
    // cheap hwnd/PID check plus <=100ms verified path+creation lease.
    internal static ForegroundProof Current(ForegroundLease lease,long now,GameTarget target)
    {
        nint hwnd=GetForegroundWindow();if(hwnd==0||GetWindowThreadProcessId(hwnd,out uint pid)==0)return new("",false);
        return CheckLease(lease,now,target,hwnd,(int)pid,true);
    }
    internal static ForegroundProof CheckLease(ForegroundLease lease,long now,GameTarget target,nint hwnd,int pid,bool alive)
    {
        if(!alive||!target.Whitelisted||!lease.Proof.Matched||lease.Pid!=target.Pid||lease.Proof.Key!=target.Key||
            lease.At<0||now<lease.At||now-lease.At>100||hwnd==0||hwnd!=lease.Hwnd||pid!=lease.Pid)
            return new("",false);
        return lease.Proof;
    }

}


// Retain the original process object through the trial so a recycled PID
// cannot reuse a previously verified foreground lease.
internal sealed class TargetLifetime : IDisposable
{
    private readonly SafeProcessHandle handle;
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint timeout);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle handle,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",EntryPoint="QueryFullProcessImageNameW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool Image(SafeProcessHandle handle,uint flags,StringBuilder path,ref int count);
    internal TargetLifetime(GameTarget target)
    {
        handle=OpenProcess(0x00101000,false,(uint)target.Pid);
        try
        {
            int length=32768;var path=new StringBuilder(length);
            if(handle.IsInvalid||!Alive||!GetProcessTimes(handle,out long time,out _,out _,out _)||
               DateTime.FromFileTimeUtc(time).Ticks!=target.Created||!Image(handle,0,path,ref length)||
               !Path.GetFullPath(path.ToString()).Equals(target.FullPath,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("所选游戏进程已经改变，请重新刷新选择。");
        }
        catch{handle.Dispose();throw;}
    }
    internal bool Alive=>!handle.IsInvalid&&!handle.IsClosed&&WaitForSingleObject(handle,0)==258;
    public void Dispose()=>handle.Dispose();
}
