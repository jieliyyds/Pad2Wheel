using Kp40Mapped;
using Kp40Mapped.Trial;

static void Require(bool result,string message){if(!result)throw new Exception(message);}
long now=10;var invalidation=new InputInvalidation();var watch=new DriverWatch(invalidation,()=>Interlocked.Read(ref now));
Require(watch.Call(()=>{now=110;return true;}),"ordinary mock invocation");
Require(!watch.Blocked&&invalidation.Generation==0,"inclusive 100ms");
watch.Call(()=>{now=211;return true;});
Require(watch.Blocked&&invalidation.Generation==1,"retired late call detected even absent watchdog sampling");
watch.Check(1000);Require(invalidation.Generation==1,"latched once");
now=300;invalidation=new();watch=new(invalidation,()=>Interlocked.Read(ref now));watch.Call(()=>{now=299;return true;});
Require(watch.Blocked&&invalidation.Generation==1,"nonmonotonic driver clock latches");
now=300;invalidation=new();watch=new(invalidation,()=>Interlocked.Read(ref now));
using var entered=new ManualResetEventSlim();using var resume=new ManualResetEventSlim();
var task=Task.Run(()=>watch.Call(()=>{entered.Set();resume.Wait();return 1;}));
try
{
    Require(entered.Wait(1000),"mock call entered");
    Interlocked.Exchange(ref now,401);watch.Check(now);
    Require(watch.Blocked&&invalidation.Generation==1&&!task.IsCompleted,"independent watchdog invalidates outstanding fake driver call");
}
finally{resume.Set();}
Require(task.Wait(1000)&&task.Result==1,"fake call retires, no concurrent driver");
watch.MarkUnconfirmed();Require(watch.Unconfirmed,"constructor/cleanup uncertainty latches");
var game=new GameTarget(123,@"C:\Games\forzahorizon5.exe",456,"Forza");
if(!OperatingSystem.IsWindows())game=game with {FullPath="/tmp/forzahorizon5.exe"};
Require(game.Whitelisted,"specific baseline game");
Require(GameWhitelist.Names.Count==50&&!GameWhitelist.Names.Contains("notepad.exe")&&!GameWhitelist.Names.Contains("steam.exe"),"only existing whitelist");
var lease=new ForegroundLease(789,123,100,new(game.Key,true));
Require(ForegroundWindows.CheckLease(lease,200,game,789,123,true).Matched,"fresh exact target");
Require(!ForegroundWindows.CheckLease(lease,201,game,789,123,true).Matched,"stale lease");
Require(!ForegroundWindows.CheckLease(lease,150,game,790,123,true).Matched,"wrong HWND");
Require(!ForegroundWindows.CheckLease(lease,150,game,789,124,true).Matched,"wrong PID");
Require(!ForegroundWindows.CheckLease(lease,150,game,789,123,false).Matched,"original process exited");
Require(!ForegroundWindows.CheckLease(lease,150,game with {Created=999},789,123,true).Matched,"recycled process generation");
Require(!ForegroundWindows.CheckLease(lease,150,game with {FullPath=Path.Combine(Path.GetDirectoryName(game.FullPath)!,"different.exe")},789,123,true).Matched,"wrong path");
// Actual mailbox implementation: a failed metadata read or different
// physical root/slot invalidates the previously accepted demand immediately.
var identity=new Identity(new string('A',64),new string('B',64),0,BindingProof.UniqueTopologyInference);
var sample=new Snapshot(identity,100,5,12000,235,255,0);
var demand=new VirtualDemand(true,NormalizedSteering.From(12000),255,235,0,100,1,1);
var epoch=new InputInvalidation();var inbox=new InputMailbox(epoch);string fail="";
Require(inbox.Publish(new(sample,""),0,r=>fail=r)&&inbox.Allows(demand,identity,120),"valid same immutable source sample");
Require(inbox.Publish(new(sample with {At=121,LT=0,RT=0},""),0,r=>fail=r)&&
    inbox.Check(demand,identity,121)==TrialSendResult.Superseded,"newer released same-identity snapshot supersedes old nonzero demand");
Require(!inbox.Publish(new(null,"metadata failed"),0,r=>fail=r)&&epoch.Generation!=0&&fail=="metadata failed"&&!inbox.Allows(demand,identity,121),"explicit failure kills previous output epoch");
epoch=new();inbox=new(epoch);
Require(inbox.Publish(new(sample,""),0,_=>{})&&
    !inbox.Publish(new(sample with {Identity=identity with {RootFingerprint=new string('C',64)},At=120},""),0,r=>fail=r)&&
    epoch.Generation!=0&&!inbox.Allows(demand,identity,121),"same-slot different real root kills old authorization");
Console.WriteLine("PASS independent watchdog and strict foreground lease synthetic tests; no device, process action, or driver I/O.");
