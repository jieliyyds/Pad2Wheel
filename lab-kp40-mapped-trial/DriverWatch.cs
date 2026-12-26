namespace Kp40Mapped.Trial;

// Independent timing monitor never performs a second driver operation while
// the first native call is unretired. It latches cancellation, then the sole
// writer retires to neutral/release on return. A hung driver is NOT a
// confirmed neutral; no competing ownership or process termination.
internal sealed class DriverWatch(InputInvalidation invalidation,Func<long>? time=null)
{
    private readonly Func<long> clock=time??(()=>WindowsReadOnly.Now);
    private long deadline=-1,started=-1;
    private int blocked,unconfirmed;
    internal bool Unconfirmed=>Volatile.Read(ref unconfirmed)!=0;
    internal void MarkUnconfirmed()=>Interlocked.Exchange(ref unconfirmed,1);
    internal bool Blocked=>Volatile.Read(ref blocked)!=0;
    internal T Call<T>(Func<T> operation,int limit=100)
    {
        long now=clock();Interlocked.Exchange(ref started,now);Interlocked.Exchange(ref deadline,now+limit);
        try{return operation();}
        finally{Check(clock());Interlocked.Exchange(ref deadline,-1);Interlocked.Exchange(ref started,-1);}
    }
    internal void Call(Action operation,int limit=100)=>Call(()=>{operation();return true;},limit);
    internal void Check(long now)
    {
        long at=Interlocked.Read(ref deadline),begin=Interlocked.Read(ref started);
        if(at>=0&&begin>=0&&(now<begin||now>at)&&Interlocked.Exchange(ref blocked,1)==0)
            invalidation.Signal();
    }
}
