using G7Probe;
using System.Runtime.InteropServices;
namespace Kp40Mapped.Trial;

internal sealed class VJoyTrialSink : ITrialSink
{
    // Keep one module reference for process life, same as DesktopVJoy, because
    // the official library maintains a notification thread.
    private static nint module;
    private readonly DriverWatch watch;
    private readonly Func<VirtualDemand,TrialSendResult> stillValid;
    private readonly Mutex control;
    private VJoy? output;
    private bool held;
    private bool disposed;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Status(uint id);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
    private static extern nint GetProcAddress(nint library,string name);

    internal VJoyTrialSink(DriverWatch watch,Func<VirtualDemand,TrialSendResult> stillValid)
    {
        this.watch=watch;this.stillValid=stillValid;
        control=new(false,@"Global\OpenBot.G7ProWheelM1.Control");
        bool entered=false;
        try
        {
            try{held=control.WaitOne(0);}catch(AbandonedMutexException){held=true;}
            if(!held)throw new InvalidOperationException("已有方向盘程序运行，本次未抢占。");
            watch.Call(()=>
            {
                if(module==0)module=VJoy.LoadVerifiedLibrary();
                if(watch.Blocked)throw new InvalidOperationException("vJoy初始化超时。");
                entered=true;output=new VJoy(true,module); // original library verifies versions, device free, XYZ, buttons, acquisition and initial neutral
            });
        }
        catch{if(entered)watch.MarkUnconfirmed();ReleaseMutex();throw;}
    }
    internal static string Preflight(DriverWatch watch)
    {
        using var guard=new Mutex(false,@"Global\OpenBot.G7ProWheelM1.Control");
        bool held;try{held=guard.WaitOne(0);}catch(AbandonedMutexException){held=true;}
        if(!held)throw new InvalidOperationException("已有方向盘程序运行，本次未抢占。");
        try{return watch.Call(ProbeReadOnly,2000);}finally{guard.ReleaseMutex();}
    }
    internal static string ProbeReadOnly()
    {
        // Caller separately confirms no running conflicting control instance.
        // No acquire/no state write. Default official DLL only.
        if(module==0)module=VJoy.LoadVerifiedLibrary();
        using var check=new VJoy(false,module);
        return "vJoy 2.2.2.0 API / 1号当前空闲 / XYZ / 14键以上通过（未获取或输出）";
    }
    public bool Send(VirtualDemand demand)=>TrySend(demand)==TrialSendResult.Sent;
    public TrialSendResult TrySend(VirtualDemand demand)
    {
        if(disposed||output==null||!demand.Eligible||watch.Blocked||demand.Buttons!=0)return TrialSendResult.Failed;
        return watch.Call(()=>
        {
            if(watch.Blocked)return TrialSendResult.Failed;
            var permission=stillValid(demand);
            if(permission!=TrialSendResult.Sent)return permission;
            output.Send(demand.Axis.Value,new Pad{Throttle=demand.Throttle,Brake=demand.Brake,Buttons=0});
            return TrialSendResult.Sent;
        });
    }
    public bool Neutral()=>output==null||watch.Call(output.Neutral);
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        try
        {
            watch.Call(()=>
            {
                output?.Dispose();output=null;
                var pointer=GetProcAddress(module,"GetVJDStatus");
                if(pointer==0)throw new InvalidOperationException("vJoy 释放状态无法确认。");
                int status=Marshal.GetDelegateForFunctionPointer<Status>(pointer)(1);
                if(status is not (1 or 2))throw new InvalidOperationException("vJoy 释放状态无法确认。");
            });
        }
        finally{ReleaseMutex();}
    }
    private void ReleaseMutex()
    {
        try{if(held){control.ReleaseMutex();held=false;}}
        finally{control.Dispose();}
    }
}
