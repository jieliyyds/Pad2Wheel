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
    }
}
