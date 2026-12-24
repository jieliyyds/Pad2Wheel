namespace G7Pro;

internal static class VJoyFirstSetupChecks
{
    internal static async Task Run(Action<bool,string> check)
    {
        var missing=new VJoyFirstSetup.Snapshot(true,3,false,true,false,true,false);
        var ready=missing with { Status=1,ValidAxesAndButtons=true,AnyConfiguredDevice=true };
        int calls=0;
        Task<bool> Launch() { calls++;return Task.FromResult(true); }
        var no=await VJoyFirstSetup.Apply(false,()=>missing,Launch);
        check(!no.Ready && calls==0,"no changes without explicit confirmation");
        var unchanged=await VJoyFirstSetup.Apply(true,()=>ready,Launch);
        check(unchanged.Ready && calls==0,"ready device is left intact");
        foreach(var blocked in new[]{missing with {AnyConfiguredDevice=true},missing with {Status=2},
            missing with {RegistryKnown=false},missing with {DriverMatches=false},missing with {EngineBusy=true},
            missing with {CliAvailable=false},missing with {Status=-1}})
        {
            var rejected=await VJoyFirstSetup.Apply(true,()=>blocked,Launch);
            check(!rejected.Ready && calls==0,"other devices, occupied, unknown, mismatched or busy never invoke CLI");
        }
        var falsePositive=await VJoyFirstSetup.Apply(true,()=>missing,Launch);
        check(!falsePositive.Ready && calls==1,"zero exit code alone never counts as ready");
        int reads=0;
        var worked=await VJoyFirstSetup.Apply(true,()=>reads++==0?missing:ready,Launch);
        check(worked.Ready && calls==2,"successful fresh SDK check permits ready");
        check(!VJoyFirstSetup.Arguments.Contains("-f") && VJoyFirstSetup.Arguments.StartsWith("1 "), "only missing Device01 created; no force");
        // Never touch the actual control mutex or driver during this regression.
        string testMutex="Pad2Wheel.VJoyFixture."+Guid.NewGuid().ToString("N");
        var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int ownedLaunches=0;
        var primary=VJoyFirstSetup.ApplyUnderControlLockAsync(true,
            ()=> finish.Task.IsCompleted ? ready : missing, ()=>
            {
                Interlocked.Increment(ref ownedLaunches);
                entered.TrySetResult(true);
                return finish.Task;
            },testMutex);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // Test simulates the elevated process remaining alive after a slow
            // wait. Neither another app worker nor a duplicate creation may start.
            var blocked=await VJoyFirstSetup.ApplyUnderControlLockAsync(true,
                ()=>missing, ()=> { Interlocked.Increment(ref ownedLaunches); return Task.FromResult(true); },
                testMutex).WaitAsync(TimeSpan.FromSeconds(5));
            check(!blocked.Ready && ownedLaunches==1 && !primary.IsCompleted,
                "elevated tool still running blocks competing setup/control entry");
            using var external=new Mutex(false,testMutex);
            bool held=external.WaitOne(0);
            if(held)external.ReleaseMutex();
            check(!held,"another engine thread cannot acquire setup mutex while tool waits");
        }
        finally { finish.TrySetResult(true); }
        check((await primary.WaitAsync(TimeSpan.FromSeconds(5))).Ready,"setup waits for process exit and fresh SDK result");
        var after=await VJoyFirstSetup.ApplyUnderControlLockAsync(true,()=>ready,
            ()=> { Interlocked.Increment(ref ownedLaunches); return Task.FromResult(true); },
            testMutex).WaitAsync(TimeSpan.FromSeconds(5));
        check(after.Ready && ownedLaunches==1,"mutex released after process and SDK verification, no duplicate creation");
    }
}
