using System.Diagnostics;
using G7Probe;

namespace G7Pro;
internal static partial class Verification
{
    private static void TestKp40NativeOffline()
    {
        // Independent synthetic metrology only: fixed known gain, proper axis
        // rotation, explicit sample clock/sequence. These are NOT KP40 units.
        var map=new MotionAxisMap(2,-1,3);
        const double gs=.1, ac=PhysicalMotionAdapter.Gravity/7600.0;
        var gb=new Vec(23,-15,7);var ab=new Vec(5,17,-12);
        Kp40SyntheticQualification Qual()=>Kp40SyntheticQualification.CreateKnownFixture(map,gs,ac,gb,ab,1);
        static byte Enc(byte v){byte[] n=[0,10,6,15,1,12,2,9,14,3,7,13,4,11,5,8];return(byte)((n[v>>4]<<4)|((v&15)^8));}
        static byte[] Packet(Vec g,Vec a,byte mode=1)
        {
            byte[] p=Enumerable.Repeat(Enc(0),64).ToArray();p[0]=2;p[1]=Enc(0x35);
            double[] v=[g.X,g.Y,g.Z,a.X,a.Y,a.Z];
            for(int i=0;i<6;i++){ushort w=unchecked((ushort)(short)Math.Round(v[i]));p[2+2*i]=Enc((byte)(w&255));p[3+2*i]=Enc((byte)(w>>8));}
            p[14]=Enc(mode);return p;
        }
        byte[] PhysicalPacket(double angle,double speed,int index=0)
        {
            double r=angle*Math.PI/180;
            // Physical upright in-plane roll about +Z. Gravity rotates -Z
            // in body coordinates. Small known quantization dither avoids
            // indistinguishable frozen-cache content during true static hold.
            var g=new Vec(0,0,speed/gs);var a=new Vec(7600*Math.Cos(r),-7600*Math.Sin(r),0);
            Vec Inverse(Vec v)=>new(-v.Y,v.X,v.Z);
            return Packet(Inverse(g)+gb+new Vec(index%3-1,0,0),Inverse(a)+ab);
        }
        byte[] valid=PhysicalPacket(30,90);
        Require(Kp40RawSix.TryDecode(valid,out var decoded)&&decoded.Gz==907&&decoded.Mode==1,"exact signed 0x35 decoder");
        var bad=valid.ToArray();bad[1]=Enc(0x21);Require(!Kp40RawSix.TryDecode(bad,out _),"ordinary status never mistaken for motion");
        Require(!Kp40RawSix.TryDecode(valid.AsSpan(0,63),out _)&&!Kp40RawSix.TryDecode(Packet(default,default),out _)&&
            !Kp40RawSix.TryDecode(Packet(gb,ab,0),out _),"malformed, all zero, invalid mode rejected");
        Require(!Kp40NativeEvidenceFeed.HardwareQualified,"real KP40 native disabled");
        try{Kp40NativeEvidenceFeed.OpenHardware();throw new InvalidOperationException("real open unexpectedly allowed");}catch(NotSupportedException){}
        foreach(var invalid in new[]{new MotionAxisMap(1,2,-3),new MotionAxisMap(1,1,3),default})
        {try{Kp40SyntheticQualification.CreateKnownFixture(invalid,gs,ac,gb,ab,1);throw new InvalidOperationException("invalid axis accepted");}catch(ArgumentException){}}
        foreach(double invalid in new[]{0,-1,double.NaN,double.PositiveInfinity})
        {try{Kp40SyntheticQualification.CreateKnownFixture(map,invalid,ac,gb,ab,1);throw new InvalidOperationException("invalid gyro units accepted");}catch(ArgumentException){}
         try{Kp40SyntheticQualification.CreateKnownFixture(map,gs,invalid,gb,ab,1);throw new InvalidOperationException("invalid accel units accepted");}catch(ArgumentException){}}

        long start=Stopwatch.Frequency*10,now=start;int count=0;
        long At(int n)=>start+(long)(n*Stopwatch.Frequency/30.0);
        var drive=new DriveSession();var still=new List<Frame>();var turn=new List<Frame>();
        using var source=new Kp40NativeEvidenceFeed(Qual(),()=>now);
        using var adapter=new PhysicalMotionAdapter(source,MotionAxisMap.Identity,()=>now);
        adapter.Open(CancellationToken.None);
        Steering actual=null;
        Frame Step(double angle,double speed,bool saveStill=false,bool saveTurn=false)
        {
            int n=++count;long at=At(n);now=at+Stopwatch.Frequency/1000;
            Require(source.Observe(new(PhysicalPacket(angle,speed,n),at,now,n,1)),"qualified synthetic sample accepted");
            Frame frame=default;int read=0;
            Require(adapter.Drain(f=>{frame=f;read++;Require(drive.Accept(f),"actual drive accepts physical frame");actual?.Update(f);})&&read==1,"real physical adapter drains one");
            if(saveStill)still.Add(frame);if(saveTurn)turn.Add(frame);
            return frame;
        }
        Step(0,0);drive.StartCalibration(now,true);
        for(int i=0;i<39;i++)Step(0,0,true);
        drive.CheckCalibration(now);Require(drive.Stage==2,"30Hz 1.3s static meets unchanged thresholds");
        Step(0,0,saveTurn:true);
        for(int i=1;i<=30;i++)Step(i*2,60,saveTurn:true);
        for(int i=0;i<25;i++)Step(60,0,saveTurn:true);
        drive.CheckCalibration(now);Require(drive.Stage==3,"real DriveSession calibration over physical SI "+drive.Message);
        var cal=Calibration.FromShortTurn(still,turn);
        Require(cal!=null,"same actual calibration function accepts synthetic physical motion");
        var center=Step(0,0);Require(drive.Center(true,default),"actual drive centered");
        actual=new Steering(cal);Require(actual.Center(center),"actual steering center");
        double position=0;
        void Hold(int n){for(int i=0;i<n;i++)Step(position,0);}
        void Move(double target,double rate)
        {
            double delta=target-position;int n=(int)Math.Round(Math.Abs(delta)*30/rate);
            Require(n>0,"nonzero motion");
            double step=delta/n,velocity=step*30;
            for(int i=1;i<=n;i++)Step(position+step*i,velocity);
            position=target;Hold(30);
            Require(Math.Abs(drive.Angle-target)<3&&Math.Abs(actual.Angle-target)<3,
                $"known independent angle {target}, drive={drive.Angle:F3}, steering={actual.Angle:F3}");
            Require(Math.Abs(drive.Angle-actual.Angle)<1.5,"same common integration paths");
        }
        Move(90,90);Move(180,45);Move(290,60);Move(360,60);Move(450,90);
        Require(actual.Output(900)>.99,"+450 reaches full-scale 900deg travel");
        Move(520,60);Require(actual.Output(900)>.999&&actual.Angle>517,"beyond travel saturates output without folding angle");
        Hold(300);Require(Math.Abs(drive.Angle-520)<3,"10-second stationary hold no major drift");
        Move(0,120);Require(Math.Abs(actual.Angle)<3&&Math.Abs(drive.Angle)<3,"return from >360 to physical zero");
        Move(-90,45);Move(-180,90);Move(-290,60);Move(-360,60);Move(-450,90);
        Require(actual.Output(900)<-.99,"-450 reaches opposite full-scale, 900 total");
        Move(-520,90);Require(actual.Output(900)<-.999&&actual.Angle< -517,"negative beyond travel retains turn count");
        Move(0,60);Require(Math.Abs(actual.Angle)<3&&Math.Abs(drive.Angle)<3,"opposite-direction return zero");

        // Unchanged common static calibration rejects movement/not still.
        var unstable=new DriveSession();var g=new Vec(0,0,14*80);
        unstable.Accept(new Frame(At(0),g,new Vec(7600,0,0)));unstable.StartCalibration(At(0),true);
        for(int i=1;i<=39;i++)unstable.Accept(new Frame(At(i),g,new Vec(7600,0,0)));
        unstable.CheckCalibration(At(39));Require(unstable.Stage==0,"unstable static gate remains fail closed");

        // Malformed/replayed/frozen/stale inputs are batch-atomic and latched.
        void FaultCase(string title,Func<Kp40NativeEvidenceFeed,Func<long,long,long,byte[],bool>,bool> exercise)
        {
            long t=start;using var feed=new Kp40NativeEvidenceFeed(Qual(),()=>t);using var bridge=new PhysicalMotionAdapter(feed,MotionAxisMap.Identity,()=>t);
            bridge.Open(CancellationToken.None);
            bool Put(long seq,long sample,long receive,byte[] p){t=receive;return feed.Observe(new(p,sample,receive,seq,1));}
            Require(Put(1,start,start,PhysicalPacket(0,0,1)),title+": initial sample");
            Require(exercise(feed,Put),title+": fault triggered");
            int leaked=0;Require(!bridge.Drain(_=>leaked++)&&leaked==0,title+": entire pending batch rejected, no output");
            Require(!bridge.Drain(_=>leaked++)&&leaked==0,title+": fault latched");
        }
        long tick=Stopwatch.Frequency/30;
        FaultCase("duplicate sensor sequence",(f,p)=>!p(1,start+tick,start+tick,PhysicalPacket(1,60,2)));
        FaultCase("unknown sequence",(f,p)=>!p(0,start+tick,start+tick,PhysicalPacket(1,60,2)));
        FaultCase("unknown sample timestamp",(f,p)=>!p(2,0,start+tick,PhysicalPacket(1,60,2)));
        FaultCase("replayed sample time",(f,p)=>!p(2,start,start+tick,PhysicalPacket(1,60,2)));
        FaultCase(">55ms integration gap",(f,p)=>!p(2,start+2*tick,start+2*tick,PhysicalPacket(1,60,2)));
        FaultCase("stale sensor cache behind host",(f,p)=>!p(2,start+tick,start+Stopwatch.Frequency,PhysicalPacket(1,60,2)));
        FaultCase("mode mismatch",(f,p)=>!p(2,start+tick,start+tick,Packet(gb,ab,2)));
        FaultCase("raw saturation",(f,p)=>!p(2,start+tick,start+tick,Packet(new Vec(31000,0,0),new Vec(0,7600,0))));
        FaultCase("frozen fields with ostensibly new counter",(f,p)=>{
            for(int i=2;i<=11;i++){bool ok=p(i,start+(i-1)*tick,start+(i-1)*tick,PhysicalPacket(0,0,1));if(!ok)return i>=8;}return false;
        });
        FaultCase("heartbeat stale",(f,p)=>{f.Heartbeat(start+Stopwatch.Frequency);return true;});
        Console.WriteLine("PASS: exact 0x35 decoder, strictly synthetic SI qualification, physical adapter + unchanged DriveSession/Steering at 30Hz, both ways +/-450 and >360 unwrap, saturation/hold/return, fail-closed timing/freeze/scale/axis/calibration. Real KP40 HARD DISABLED.");
    }
}
