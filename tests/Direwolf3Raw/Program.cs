using G7Pro.FlydigiDirewolf3;
using System.Reflection;

int assertions=0;
void Check(bool pass,string description)
{
    ++assertions;
    if(!pass)throw new InvalidOperationException(description);
}
static byte[] Identity()
{
    // Synthesized fields only from the public identity description, never a
    // copied third-party capture. Unused/private identifier fields remain 0.
    var b=new byte[32]; b[0]=4;b[1]=255;b[3]=95;b[9]=0x15;b[10]=0x53;
    b[13]=0;b[15]=0xEC;return b;
}
static byte[] State(byte lt=0,byte rt=0)
{
    var b=new byte[32]; b[0]=4;b[1]=0xFE;
    // Signed extremes + split yaw; distinguish accel source fields.
    b[26]=0;b[27]=0x80;b[18]=0xFF;b[19]=0x12;b[20]=0x7F;
    b[29]=0xFF;b[30]=0xFF;
    b[11]=1;b[12]=0;b[15]=0xFF;b[16]=0xFF;b[13]=0;b[14]=1;
    b[23]=lt;b[24]=rt;return b;
}
var evidence=new UsbEvidence(0x04b4,0x2412,0x0100,2,0xFFA0,1,32,32,
    4,5,true,true,true,true);
var id=Identity();
Check(RawProtocol.IsExactReceiver(evidence),"exact metadata");
Check(RawProtocol.TryIdentity(id,out var identity)&&RawProtocol.Matches(evidence,identity),"strict identity");
foreach(var bad in new[] {
    evidence with{Vendor=0x045e},evidence with{Product=0x028e},evidence with{Revision=2},
    evidence with{Interface=1},evidence with{UsagePage=0xFFEE},evidence with{Usage=0},
    evidence with{InputBytes=31},evidence with{OutputBytes=64},
    evidence with{InputId=5},evidence with{OutputId=4},evidence with{SameUsbRoot=false},
    evidence with{UniqueNativeEndpoint=false},evidence with{DInputReceiverConfirmed=false},
    evidence with{ReceiverMarkerConfirmed=false}, default(UsbEvidence)})
    Check(!RawProtocol.Matches(bad,identity),"reject ambiguous/wrong/no device metadata");
foreach(var (index,value) in new (int,byte)[]{(0,5),(1,0xFE),(3,84),(3,132),
    (3,130),(9,0x14),(10,0x53^1),(13,1),(15,0),(15,0xEF)})
{
    var wrong=Identity();wrong[index]=value;
    Check(!RawProtocol.TryIdentity(wrong,out _),"wrong identity field");
}
Check(!RawProtocol.TryIdentity(id.AsSpan(0,31),out _),"identity short");
Check(!RawProtocol.TryIdentity(new byte[33],out _),"identity padded");
var falseIdentity=State();falseIdentity[15]=0xEC;
Check(!RawProtocol.TryIdentity(falseIdentity,out _),"state byte15=EC does not become identity");
Check(!RawProtocol.TryState(id,out _),"identity never state");
Check(RawProtocol.TryState(State(54,203),out var decoded)&&decoded==new RawCounts(
    short.MinValue,short.MaxValue,-1,1,-1,256,54,203),"signed split yaw and independent fields");
for(int n=0;n<=255;n++)
{
    Check(RawProtocol.TryState(State((byte)n,0),out var l)&&l.LT==n&&l.RT==0,"LT all 256 levels");
    Check(RawProtocol.TryState(State(0,(byte)n),out var r)&&r.RT==n&&r.LT==0,"RT all 256 levels");
    Check(RawProtocol.TryState(State((byte)n,(byte)(255-n)),out var both)&&
        both.LT==n&&both.RT==255-n,"independent both fields (synthetic only)");
}
var stationary=new byte[32];stationary[0]=4;stationary[1]=0xFE;stationary[14]=1;
Check(RawProtocol.TryState(stationary,out var stat)&&stat.Gx==0&&stat.Gy==0&&stat.Gz==0,"stationary gravity accepted");
stationary[14]=0;stationary[23]=255;
Check(!RawProtocol.TryState(stationary,out var zero)&&zero==default,"buttons only not native motion");
Check(!RawProtocol.TryState(State().AsSpan(1),out _),"bad length");
Check(!RawProtocol.TryState(new byte[33],out _),"padded length");
Check(!new DiagnosticSequence().TryBind(default,id,1),"no-device metadata stops before binding");
Check(!new DiagnosticSequence().TryBind(evidence,id,0),"missing epoch");
DiagnosticSequence Bound()
{
    var s=new DiagnosticSequence();Check(s.TryBind(evidence,id,1),"bind");
    return s;
}
var seq=Bound();
Check(!seq.IsFresh(1),"unseen frame not ready");
Check(seq.Push(State(),1,1,100,100,out _),"first");
Check(seq.Push(State(20,30),1,2,200,200,out _)&&seq.IsFresh(250199),"fresh boundary");
Check(!seq.IsFresh(250200)&&seq.Faulted&&!seq.Push(State(),1,3,250201,250201,out _),"timeout latch");
foreach(var wrong in new (long epoch,long count,long at,long now)[] {
    (2,2,110,110),(1,1,110,110),(1,3,110,110),(1,2,100,100),
    (1,2,99,110),(1,2,110,109),(1,2,250100,250100),(1,2,110,250110)})
{
    var s=Bound(); Check(s.Push(State(),1,1,100,100,out _),"start");
    Check(!s.Push(State(),wrong.epoch,wrong.count,wrong.at,wrong.now,out var failed)&&
        failed==default&&s.Faulted&&!s.Push(State(),1,2,120,120,out _),"fail-closed sequence/epoch/freshness");
}
var invalid=Bound();
Check(!invalid.Push(new byte[32],1,1,100,100,out var malformed)&&malformed==default&&invalid.Faulted,"first malformed stops");
var rebinding=Bound();Check(!rebinding.TryBind(evidence,id,2)&&rebinding.Faulted,"no in-place rebind");
Console.WriteLine($"PASS {assertions} pure decoder / synthetic no-device metadata / sequence tests; no hardware IO, no driving, raw fixture only.");
