using System.Threading;
using Kp40Mapped;
namespace G7Pro;
internal static partial class Verification
{
    // Exercises the exact production deadline guard, never VJoy.Open, a native
    // handle or a real controller. A deliberately blocked managed action models
    // the native call boundary; no simulated input is used to claim hardware.
    private static void TestMappedDriverWatch()
    {
        var identity=new Identity(new string('A',64),new string('B',64),0,BindingProof.UniqueTopologyInference);
        using(var input=new Kp40Input(identity))using(var watch=new Kp40MappedDriver(input))
        {
            watch.Start();
            for(int i=0;i<32;i++)Require(watch.Call(()=>42,2000)==42&&!watch.Blocked&&!input.Revoked,"timely call retires without false expiration across operation stamps");
        }
        using(var input=new Kp40Input(identity))using(var watch=new Kp40MappedDriver(input))using(var entered=new ManualResetEventSlim())using(var finish=new ManualResetEventSlim())
        {
            watch.Start();
            Task pending=Task.Factory.StartNew(()=>watch.Call(()=>{entered.Set();finish.Wait();return true;},50),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            try
            {
                Require(entered.Wait(3000),"managed blocked action entered");
                Require(SpinWait.SpinUntil(()=>watch.Blocked&&input.Revoked,3000),"independent real watchdog revokes permission while sole call remains blocked");
                Require(!pending.IsCompleted&&input.Fault==Kp40InputFault.Timing,"no second writer or false retirement while managed native-boundary placeholder blocks");
            }
            finally{finish.Set();pending.GetAwaiter().GetResult();}
            Require(watch.Blocked&&input.Revoked,"blocked permission remains latched after actual return");
        }
        using(var input=new Kp40Input(identity))using(var watch=new Kp40MappedDriver(input))
        {
            // Without the background observer, actual call retirement still
            // latches a missed deadline; this checks the finally path itself.
            watch.Call(()=>{Thread.Sleep(80);return 1;},20);
            Require(watch.Blocked&&input.Revoked,"late retirement independently latches invalidity even without watchdog scheduling");
        }
        Console.WriteLine("PASS: exact mapped driver watchdog, timely repeated operations, currently blocked action revocation, actual late return latch; managed-only/no hardware or vJoy.");
    }
}
