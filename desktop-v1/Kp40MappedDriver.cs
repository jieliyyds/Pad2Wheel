using System.Runtime.InteropServices;
using G7Probe;
using Kp40Mapped;
namespace G7Pro;

// One writer remains the normal Engine owner. A separate timing observer
// invalidates the input on a blocked native call; it never competes for vJoy.
internal sealed class Kp40MappedDriver(Kp40Input input) : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private Task watchdog;
    private sealed record Operation(long Started,long Deadline,bool Expired=false);
    private Operation active;
    private int blocked,unconfirmed;
    internal bool Blocked=>Volatile.Read(ref blocked)!=0;
    internal bool Unconfirmed=>Volatile.Read(ref unconfirmed)!=0;
    internal void Start()=>watchdog=Task.Factory.StartNew(()=>{while(!stop.IsCancellationRequested){Check();stop.Token.WaitHandle.WaitOne(5);}},CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    private void Check()
    {
        var stamp=Volatile.Read(ref active);if(stamp==null)return;
        if(stamp.Expired){MarkBlocked();return;}
        long now=WindowsReadOnly.Now;
        if((now<stamp.Started||now>stamp.Deadline)&&ReferenceEquals(Interlocked.CompareExchange(ref active,stamp with{Expired=true},stamp),stamp))
        MarkBlocked();
    }
    private void MarkBlocked(){Interlocked.Exchange(ref blocked,1);input.Invalidate(Kp40InputFault.Timing);}
    internal T Call<T>(Func<T> operation,int limit=100)
    {
        long now=WindowsReadOnly.Now;Volatile.Write(ref active,new Operation(now,now+limit));
        try{return operation();}finally
        {
            // Atomically retire first; an expired stamp won before retirement
            // must be observed and latched by this sole driver writer.
            var retired=Interlocked.Exchange(ref active,null);long ended=WindowsReadOnly.Now;
            if(retired!=null&&(retired.Expired||ended<retired.Started||ended>retired.Deadline))MarkBlocked();
        }
    }
    internal void Call(Action operation,int limit=100)=>Call(()=>{operation();return true;},limit);
    internal void Uncertain()=>Interlocked.Exchange(ref unconfirmed,1);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Status(uint id);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)] private static extern nint GetProcAddress(nint module,string name);
    internal void Release(VJoy output)
    {
        try
        {
            Call(output.Dispose);
            // Check actual status through the same verified DesktopVJoy module.
            var pointer=GetProcAddress(DesktopVJoy.Instance.Module,"GetVJDStatus");
            if(pointer==0||Call(()=>Marshal.GetDelegateForFunctionPointer<Status>(pointer)(1)) is not (1 or 2))
                throw new UserIssue("Windows 未确认虚拟方向盘释放。");
        }
        catch{Uncertain();throw;}
    }
    public void Dispose(){stop.Cancel();try{watchdog?.GetAwaiter().GetResult();}finally{stop.Dispose();}}
}
