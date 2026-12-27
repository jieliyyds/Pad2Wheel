#nullable enable
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace G7Pro;

// Real exact game identity for one explicit KP40 experiment. FullPath and
// PID are session-only proof, never put in diagnostic/report or UI logging.
internal sealed record Kp40MappedTarget(string ProfileId,int Pid,string FullPath,long Created)
{
    public override string ToString()=>ProfileId; // no path, PID or creation
}
internal sealed record Kp40ForegroundLease(Kp40MappedTarget? Target,nint Hwnd,long At)
{
    internal static readonly Kp40ForegroundLease Empty=new(null,0,-1);
}
internal sealed record Kp40ForegroundView(Kp40MappedTarget? Target,GameProfile? Profile,
    bool Matched,bool OwnWindow,bool ShellTransition,bool TargetForeground,bool Revoked,string Failure,
    MappedTargetCode Code=MappedTargetCode.Searching,bool WindowMissing=false)
{
    internal bool Selecting=>Target==null&&!Revoked;
}

/// <summary>
/// Reuses the existing main-program Routing and GameProfile whitelist.
/// A new instance is created only by the explicit per-session Arm gesture.
/// OwnWindow, ShellTransition, and TargetForeground are pending-stage hints,
/// not permission to drive; only Matched means a current verified lease.
/// No game launch, termination, settings change, device operation or vJoy.
/// </summary>
internal sealed class Kp40PendingSwitch
{
    private long unrelatedAt=-1,missingAt=-1;
    internal void Reset(){unrelatedAt=missingAt=-1;}
    internal bool Keep(Kp40ForegroundView foreground,long now,bool selectingGrace)
    {
        if(foreground.OwnWindow||foreground.ShellTransition||foreground.TargetForeground)
        {Reset();return true;}
        if(foreground.WindowMissing)
        {
            if(unrelatedAt>=0)return now>=unrelatedAt&&now-unrelatedAt<=100;
            if(missingAt<0)missingAt=now;
            return now>=missingAt&&now-missingAt<=500;
        }
        missingAt=-1;
        if(selectingGrace){unrelatedAt=-1;return true;}
        if(unrelatedAt<0)unrelatedAt=now;
        return now>=unrelatedAt&&now-unrelatedAt<=100;
    }
}
internal sealed class Kp40MappedForeground : IDisposable
{
    private sealed record State(Kp40MappedTarget? Target,Kp40ForegroundLease Lease,bool Revoked,string Failure, MappedTargetCode Code=MappedTargetCode.Searching);
    private State state=new(null,Kp40ForegroundLease.Empty,false,"");
    private readonly string profileId;
    private readonly Func<Routing> routing;
    private Kp40ProcessLifetime? lifetime;
    private readonly TaskCompletionSource completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenRegistration registration;
    private int opened;
    internal Kp40MappedForeground(string explicitProfileId,Func<Routing> routing)
    {
        if(string.IsNullOrWhiteSpace(explicitProfileId))throw new ArgumentException("请先明确选择白名单游戏。",nameof(explicitProfileId));
        profileId=explicitProfileId;this.routing=routing??throw new ArgumentNullException(nameof(routing));
    }
    internal Task Completion=>completion.Task;
    internal bool ClosingConfirmed=>Completion.IsCompletedSuccessfully;
    internal void Open(CancellationToken token)
    {
        if(Interlocked.CompareExchange(ref opened,1,0)!=0)
            throw new InvalidOperationException("此轮游戏授权已经打开或撤销。");
        try
        {
            registration=token.Register(()=>Revoke("本轮游戏授权已取消。"));
            if(Volatile.Read(ref state).Revoked){Finish();return;}
            new Thread(Work){Name="Pad2Wheel KP40 game foreground proof",IsBackground=true}.Start();
        }
        catch{Revoke("白名单进程核对未启动。");Finish();throw;}
    }

    // Pure check using current main configuration and the exact identity
    // captured at Arm. Do not copy the obsolete separate standalone list.
    internal static GameProfile? Match(Routing rules,Kp40MappedTarget target)
    {
        if(target.Pid<=0||target.Created<=0||string.IsNullOrWhiteSpace(target.FullPath))return null;
        try
        {
            var name=Path.GetFileName(target.FullPath);
            var matched=rules.Match(name,()=>target.FullPath);
            // The race engine must be the appropriate edition, not the
            // AC menu alias, Launcher, or stale path/name.
            return matched is {Allowed:true}&&matched.Id==target.ProfileId&&
                GameExecutable.IsTargetMatch(matched,target.FullPath,matched.Platform)?matched:null;
        }
        catch{return null;}
    }
    internal static bool CheckLease(Kp40ForegroundLease lease,Kp40MappedTarget target,nint hwnd,int pid,long now,
        bool alive,bool stillAllowed) =>
        alive&&stillAllowed&&hwnd!=0&&lease.Hwnd==hwnd&&pid==target.Pid&&lease.Target==target&&
        lease.At>=0&&now>=lease.At&&now-lease.At<=100;

    // The sole output owner calls this immediately before each acquire/send.
    // Native operations here are cheap hwnd/PID/WaitForSingleObject(0).
    // No process enumeration, path query, or cross-thread UI invocation.
    internal Kp40ForegroundView Current(Routing rules)
    {
        var before=Volatile.Read(ref state);
        nint hwnd=0;uint pid=0;bool own=false,shell=false;
        try
        {
            if(OperatingSystem.IsWindows())
            {
                hwnd=GetForegroundWindow();
                if(hwnd!=0&&GetWindowThreadProcessId(hwnd,out pid)!=0)
                {
                    own=pid==Environment.ProcessId;
                    // Shell transition recognition is pending-only. Avoid even
                    // class-name work in the usual steady-state game output.
                    if(!own&&before.Target?.Pid!=pid)shell=IsShellTransition(hwnd);
                }
            }
            bool missing=hwnd==0||pid==0;
            if(before.Revoked)return new(before.Target,null,false,own,shell,false,true,before.Failure,before.Code,missing);
            var target=before.Target;
            if(target==null)return new(null,null,false,own,shell,false,false,"",before.Code,missing);
            var profile=Match(rules,target);
            if(profile!=null)profile=Match(routing(),target); // recheck live whitelist
            if(profile==null)
            {
                Revoke("所选游戏的白名单、路径或版本规则已变化。",MappedTargetCode.RuleMismatch);
                return new(target,null,false,own,shell,false,true,Volatile.Read(ref state).Failure,MappedTargetCode.RuleMismatch,missing);
            }
            var process=Volatile.Read(ref lifetime);
            bool alive=process?.Alive==true;
            if(!alive)
            {
                Revoke("所选游戏已退出或进程身份失效。",MappedTargetCode.ProcessEnded);
                return new(target,null,false,own,shell,false,true,Volatile.Read(ref state).Failure,MappedTargetCode.ProcessEnded,missing);
            }
            bool samePid=pid==target.Pid&&hwnd!=0;
            if(!samePid)return new(target,profile,false,own,shell,false,false,"",missing?MappedTargetCode.ForegroundUnavailable:own?MappedTargetCode.OwnForeground:shell?MappedTargetCode.ShellTransition:MappedTargetCode.OtherForeground,missing);
            // Use the freshest immutable lease after the cheap native checks;
            // a newly published compatible lease may win without losing a
            // frame. The original process lifetime must still be retained.
            var latest=Volatile.Read(ref state);
            if(latest.Revoked||latest.Target!=target)return new(target,null,false,own,shell,false,true,latest.Failure,latest.Code,missing);
            // GetWindowThreadProcessId returns a nonzero thread ID, not
            // Boolean. Validate the second window and PID explicitly.
            bool sameWindow=GetForegroundWindow()==hwnd&&GetWindowThreadProcessId(hwnd,out uint currentPid)!=0&&currentPid==pid;
            var final=Volatile.Read(ref state);
            long now=Kp40Mapped.WindowsReadOnly.Now;
            profile=Match(routing(),target);
            if(profile==null)
            {
                Revoke("所选游戏的白名单、路径或版本规则已变化。",MappedTargetCode.RuleMismatch);
                return new(target,null,false,own,shell,false,true,Volatile.Read(ref state).Failure,MappedTargetCode.RuleMismatch,missing);
            }
            if(final.Revoked||final.Target!=target)return new(target,null,false,own,shell,false,true,final.Failure,final.Code,missing);
            bool current=sameWindow&&CheckLease(final.Lease,target,hwnd,(int)pid,now,process!.Alive,true);
            var terminal=Volatile.Read(ref state);
            if(terminal.Revoked||terminal.Target!=target)return new(target,null,false,own,shell,false,true,terminal.Failure,terminal.Code,missing);
            current=current&&CheckLease(terminal.Lease,target,hwnd,(int)pid,Kp40Mapped.WindowsReadOnly.Now,process!.Alive,true);
            return new(target,profile,current,own,shell,sameWindow,false,"",current?MappedTargetCode.Matched:MappedTargetCode.AwaitLease,missing);
        }
        catch
        {
            Revoke("Windows 前台进程核对失败。",MappedTargetCode.ReadFailed);
            var latest=Volatile.Read(ref state);
            return new(latest.Target,null,false,false,false,false,true,latest.Failure,latest.Code);
        }
    }

    private void Work()
    {
        Kp40ProcessLifetime? held=null;
        try
        {
            if(!OperatingSystem.IsWindows()){Revoke("北通映射需要 Windows。",MappedTargetCode.ReadFailed);return;}
            if(Volatile.Read(ref state).Revoked)return;
            var rules=routing();
            var profiles=rules.Games.Where(g=>g.Id==profileId&&g.Allowed).ToArray();
            if(profiles.Length!=1||!rules.Auto&&rules.Selected!=profileId)
            {Revoke("所选游戏未被当前白名单授权。",MappedTargetCode.RuleMismatch);return;}
            // Select one already-running game; never start it, infer one
            // from a matching PID alone, or silently follow a later game.
            var matches=new List<Kp40ProcessLifetime>();
            var seen=new HashSet<int>();bool rejectedPath=false;
            try
            {
                foreach(string name in GameCatalog.ProcessNames(profiles[0]).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(n=>GameCatalog.TargetMatches(profiles[0],n,profiles[0].Platform)))
                {
                    var processes=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name));
                    try
                    {
                        foreach(var process in processes)
                        {
                            if(Volatile.Read(ref state).Revoked)return;
                            if(process.Id==Environment.ProcessId||!seen.Add(process.Id))continue;
                            // MainWindowHandle is a cached display heuristic; it can
                            // be zero for a minimized/hidden or not-yet-created
                            // window. Retain only the exact process lifetime here.
                            // Observe/Current still MUST prove the actual current
                            // foreground HWND belongs to that same unique PID.
                            var candidate=Kp40ProcessLifetime.Open(profileId,process.Id);
                            if(candidate==null){Revoke("同名游戏进程的身份无法核对。",MappedTargetCode.UnreadableIdentity);return;}
                            if(Match(rules,candidate.Target)==null){rejectedPath=true;candidate.Dispose();continue;}
                            matches.Add(candidate);
                            if(matches.Count>1){Revoke("找到多个同款游戏进程，无法安全选定。",MappedTargetCode.Ambiguous);return;}
                        }
                    }
                    finally{foreach(var process in processes)process.Dispose();}
                }
                if(matches.Count!=1){Revoke(rejectedPath?"同名游戏未通过当前路径或版别规则；未输出。":"请先打开所选白名单游戏，再点首页「启用方向盘」；已完成校准无需重做。",rejectedPath?MappedTargetCode.RuleMismatch:MappedTargetCode.NoCandidate);return;}
                held=matches[0];matches.Clear();
            }
            finally{foreach(var candidate in matches)candidate.Dispose();}
            var target=held.Target;
            Volatile.Write(ref lifetime,held);
            var before=Volatile.Read(ref state);
            if(before.Revoked||!ReferenceEquals(Interlocked.CompareExchange(ref state,new State(target,Kp40ForegroundLease.Empty,false,"",MappedTargetCode.Found),before),before))return;
            while(true)
            {
                var prior=Volatile.Read(ref state);
                if(prior.Revoked)return;
                var profile=Match(routing(),target);
                if(profile==null){Revoke("所选游戏的白名单、路径或版本规则已变化。",MappedTargetCode.RuleMismatch);return;}
                if(!held.Verify()){Revoke("所选游戏已退出或进程身份失效。",MappedTargetCode.ProcessEnded);return;}
                var observed=Observe(target);
                if(!ReferenceEquals(Interlocked.CompareExchange(ref state,new State(target,observed,false,"",MappedTargetCode.Found),prior),prior))return;
                Thread.Sleep(25);
            }
        }
        catch{Revoke("Windows 白名单进程核对失败。",MappedTargetCode.ReadFailed);}
        finally
        {
            // Invalidation first; held handle disposal cannot leave a lease
            // that might authorize output after target lifetime is gone.
            Revoke("本轮游戏授权已结束。");
            Volatile.Write(ref lifetime,null);held?.Dispose();Finish();
        }
    }

    private static Kp40ForegroundLease Observe(Kp40MappedTarget target)
    {
        nint hwnd=GetForegroundWindow();
        if(hwnd==0||GetWindowThreadProcessId(hwnd,out uint pid)==0||pid!=target.Pid)return Kp40ForegroundLease.Empty;
        long at=Kp40Mapped.WindowsReadOnly.Now;
        if(GetForegroundWindow()!=hwnd||GetWindowThreadProcessId(hwnd,out uint again)==0||again!=pid)
            return Kp40ForegroundLease.Empty;
        return new(target,hwnd,at);
    }
    private void Revoke(string fixedReason,MappedTargetCode code=MappedTargetCode.Retired)
    {
        while(true)
        {
            var prior=Volatile.Read(ref state);
            if(prior.Revoked)return;
            var revoked=new State(prior.Target,Kp40ForegroundLease.Empty,true,fixedReason,code);
            if(ReferenceEquals(Interlocked.CompareExchange(ref state,revoked,prior),prior))return;
        }
    }
    internal Task Stop()
    {
        Revoke("本轮游戏授权已结束。");
        if(Interlocked.CompareExchange(ref opened,2,0)==0)completion.TrySetResult();
        return Completion;
    }
    private void Finish(){registration.Dispose();Interlocked.Exchange(ref opened,2);completion.TrySetResult();}
    public void Dispose()=>_ = Stop();

    [DllImport("user32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetForegroundWindow();
    internal static bool OwnForeground()
    {
        if(!OperatingSystem.IsWindows())return false;
        var window=GetForegroundWindow();return window!=0&&GetWindowThreadProcessId(window,out uint pid)!=0&&pid==Environment.ProcessId;
    }
    [DllImport("user32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetClassNameW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ClassName(nint hwnd,StringBuilder value,int count);
    private static bool IsShellTransition(nint hwnd)
    {
        var value=new StringBuilder(256);
        return hwnd!=0&&ClassName(hwnd,value,value.Capacity)>0&&
            value.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "MultitaskingViewFrame" or "TaskSwitcherWnd";
    }
}

// Read-only retained process object. 0x00101000 is SYNCHRONIZE |
// PROCESS_QUERY_LIMITED_INFORMATION; no terminate, remote memory, or writes.
internal sealed class Kp40ProcessLifetime : IDisposable
{
    private readonly SafeProcessHandle handle;
    internal Kp40MappedTarget Target { get; }
    private Kp40ProcessLifetime(SafeProcessHandle handle,Kp40MappedTarget target)
    {this.handle=handle;Target=target;}
    internal static Kp40ProcessLifetime? Open(string profile,int pid)
    {
        if(pid<=0)return null;
        var handle=OpenProcess(0x00101000,false,(uint)pid);
        try
        {
            if(handle.IsInvalid||!ReadIdentity(handle,out string path,out long created))return null;
            var target=new Kp40MappedTarget(profile,pid,path,created);
            var owner=new Kp40ProcessLifetime(handle,target);
            handle=null!;
            return owner;
        }
        catch{return null;}
        finally{handle?.Dispose();}
    }
    internal bool Alive
    {
        get{try{return !handle.IsInvalid&&!handle.IsClosed&&WaitForSingleObject(handle,0)==258;}catch{return false;}}
    }
    internal bool Verify()
    {
        try{return ReadIdentity(handle,out string path,out long created)&&created==Target.Created&&
            path.Equals(Target.FullPath,StringComparison.OrdinalIgnoreCase);}
        catch{return false;}
    }
    private static bool ReadIdentity(SafeProcessHandle handle,out string path,out long created)
    {
        path="";created=0;
        if(handle.IsInvalid||handle.IsClosed||WaitForSingleObject(handle,0)!=258||
            !GetProcessTimes(handle,out long createdFileTime,out _,out _,out _))return false;
        int length=32768;var buffer=new StringBuilder(length);
        if(!Image(handle,0,buffer,ref length)||!Path.IsPathFullyQualified(buffer.ToString()))return false;
        path=Path.GetFullPath(buffer.ToString());
        created=DateTime.FromFileTimeUtc(createdFileTime).Ticks;
        return created>0&&WaitForSingleObject(handle,0)==258;
    }
    public void Dispose()=>handle.Dispose();
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint timeout);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle handle,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",EntryPoint="QueryFullProcessImageNameW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool Image(SafeProcessHandle handle,uint flags,StringBuilder path,ref int count);
}
