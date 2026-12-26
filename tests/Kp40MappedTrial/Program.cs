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
var demand=new VirtualDemand(true,NormalizedSteering.From(12000),255,235,0,false,100,1,1);
var epoch=new InputInvalidation();var inbox=new InputMailbox(epoch);string fail="";
Require(inbox.Publish(new(sample,""),0,r=>fail=r)&&inbox.Allows(demand,identity,120),"valid same immutable source sample");
Require(inbox.Publish(new(sample with {At=121,LT=0,RT=0},""),0,r=>fail=r)&&
    inbox.Check(demand,identity,121)==TrialSendResult.Superseded,"newer released same-identity snapshot supersedes old nonzero demand");
Require(!inbox.Publish(new(null,"metadata failed"),0,r=>fail=r)&&epoch.Generation!=0&&fail=="metadata failed"&&!inbox.Allows(demand,identity,121),"explicit failure kills previous output epoch");
epoch=new();inbox=new(epoch);
Require(inbox.Publish(new(sample,""),0,_=>{})&&
    !inbox.Publish(new(sample with {Identity=identity with {RootFingerprint=new string('C',64)},At=120},""),0,r=>fail=r)&&
    epoch.Generation!=0&&!inbox.Allows(demand,identity,121),"same-slot different real root kills old authorization");
// Real prompt ACK clears earlier preview samples; even a late-arriving
// snapshot whose host receive time precedes the ACK is not a center sample.
var session=new PreviewSession();Require(session.Start(identity,true),"center selection");
long t=0;
for(int i=0;i<18;i++){t+=33;Require(session.Accept(sample with {At=t,LX=0,LT=0,RT=0,Keys=0},t),"pre-cue samples");}
Require(session.Ready(t),"old preview center would have been sufficient");
long ack=t+30;session.BeginCenterWindow(ack);
var intent=new CenterIntent();intent.Begin(ack,true);
t+=10;Require(session.Accept(sample with {At=t,LX=0,LT=0,RT=0,Keys=0},ack),"late old receive");
Require(!session.Ready(ack)&&!intent.TryComplete(session,ack,false),"pre-ACK evidence cannot confirm");
t=ack;
for(int i=0;i<18;i++){t+=33;Require(session.Accept(sample with {At=t,LX=0,LT=0,RT=0,Keys=0},t),"post-cue samples");}
Require(intent.TryComplete(session,t,false)&&session.State==Status.Centered,"explicit initial center consent plus fresh stable evidence auto advances");
// No explicit consent and expired auto consent cannot center a valid source.
var extra=new CenterIntent();extra.Begin(t,false);Require(!extra.TryComplete(session,t,false),"no implied consent");
extra.Begin(t,true);Require(!extra.Waiting(t+5001),"bounded automatic consent");
Require(extra.TryComplete(session,t,true),"explicit manual fallback");
// Span may satisfy the old Ready check while asymmetric normalized noise
// still exceeds the exact existing deadzone cap. The displayed/automatic
// center eligibility must match Recenter, and recover after calmer samples.
var noisy=new PreviewSession();Require(noisy.Start(identity,true),"noisy center selection");
long noiseAt=0;noisy.BeginCenterWindow(0);var noiseIntent=new CenterIntent();noiseIntent.Begin(0,true);
for(int i=0;i<17;i++){noiseAt+=33;Require(noisy.Accept(sample with {At=noiseAt,LX=-6900,LT=0,RT=0,Keys=0},noiseAt),"asymmetric center noise");}
noiseAt+=33;Require(noisy.Accept(sample with {At=noiseAt,LX=-1900,LT=0,RT=0,Keys=0},noiseAt),"last outlier within raw span");
Require(noisy.Ready(noiseAt)&&!noisy.CanRecenter(noiseAt)&&!noisy.View(noiseAt).CenterReady&&noisy.CenterGuide(noiseAt).Contains("波动")&&
    !noiseIntent.TryComplete(noisy,noiseAt,false)&&noiseIntent.Waiting(noiseAt),"center display and auto gate exactly match fit, retain explicit window");
for(int i=0;i<20;i++){noiseAt+=33;Require(noisy.Accept(sample with {At=noiseAt,LX=-6900,LT=0,RT=0,Keys=0},noiseAt),"calmer measured hold");}
Require(noisy.CanRecenter(noiseAt)&&noisy.View(noiseAt).CenterReady&&noiseIntent.TryComplete(noisy,noiseAt,false),"real calmer input automatically advances with still valid consent");
var reportFixture=new TrialSummary("forzahorizon5.exe",@"device USB\VID_SECRET root serial123 path C:\Users\secret",48,42,true,.05,1,32,19,18,7,1,false,false,2,3,0,0);
string report=TrialReport.Build(reportFixture);
foreach(var (reason,code) in new[]{
    ("方向步骤未及时完成，未获取vJoy。","MappingIncomplete"),
    ("本次映射转向证据不足，未获取vJoy。","MappingIncomplete"),
    ("未及时读到唯一合法目标，未获取vJoy。","InputIdentity"),
    ("先正常退出北通客户端、更新工具和其他 Pad2Wheel 实例；不强制结束","Busy"),
    ("vJoy不可用、获取时状态改变","VJoyUnavailable"),
    ("vJoy不可用、已被占用或获取时状态改变，已安全停止。","AcquireOrGateFailed"),
    ("输出授权或新鲜度失效；已停止。","OutputGateOrFreshness"),
    ("输入断流、时间或身份变化；已停止，需重新选择。","InputTimingOrIdentity")})
    Require(TrialReport.Build(reportFixture with {StopReason=reason}).Contains("最终停止原因="+code+"："),"exact anonymous stop code "+code);
Require(!report.Contains("VID_SECRET")&&!report.Contains("serial123")&&!report.Contains("Users")&&report.Contains("实际成功UpdateVJD三轴写入次数=32")&&report.Contains("非零转向写入=18"),"report anonymous and actual counts");
string temp=Path.Combine(Path.GetTempPath(),"kp40-v2-report-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    string? first=TrialReport.SaveUnique(temp,report),second=TrialReport.SaveUnique(temp,report);
    Require(first!=null&&second!=null&&first!=second&&File.ReadAllText(first)==report&&File.ReadAllText(second)==report,"unique automatic report no overwrite");
}
finally
{
    foreach(string file in Directory.GetFiles(temp))File.Delete(file);
    Directory.Delete(temp);
}
Console.WriteLine("PASS independent watchdog and strict foreground lease synthetic tests; no device, process action, or driver I/O.");
