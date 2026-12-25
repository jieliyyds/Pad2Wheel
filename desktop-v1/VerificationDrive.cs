using System.Diagnostics;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    private static void TestMotion(List<string> proof)
    {
        long start = Stopwatch.GetTimestamp();
        long At(double seconds) => start + (long)(Stopwatch.Frequency * seconds);
        Frame Motion(double seconds, double angle, double speed)
        {
            double r = angle * Math.PI / 180;
            return new Frame(At(seconds), new Vec(4 - 14 * speed, 1, -2), new Vec(7600 * Math.Cos(r), 7600 * Math.Sin(r), 800));
        }
        DriveSession Calibrated()
        {
            var drive = new DriveSession();
            drive.Accept(Motion(0, 0, 0));
            drive.StartCalibration(At(0), true);
            for (int i = 1; i <= 157; i++) Require(drive.Accept(Motion(i / 125.0, 0, 0)), "125 Hz 样本逐帧进入");
            drive.CheckCalibration(At(1.26));
            Require(drive.Stage == 2, "静置阶段");
            for (int i = 158; i <= 410; i++)
            {
                double seconds = i / 125.0;
                double change = Math.Clamp((seconds - 1.26) * 60, 0, 60);
                drive.Accept(Motion(seconds, change, change is > 0 and < 60 ? 60 : 0));
                drive.CheckCalibration(At(seconds));
            }
            Require(drive.Stage == 3, "短转阶段 " + drive.Message);
            drive.Accept(Motion(3.32, 0, 0));
            drive.Center(true, new Pad { Throttle = 8 });
            Require(drive.Stage == 3, "扳机按下时禁止接通");
            drive.Center(true, new Pad());
            Require(drive.Stage == 4 && drive.MaySend(true, new Pad()), "回中与接通");
            return drive;
        }

        var drive = Calibrated();
        Require(drive.UpdateInput(At(3.321), true, false, default), "按键稳定");
        Require(!drive.UpdateInput(At(3.35), false, false, default) && drive.ResumePending &&
            !drive.MaySend(false, default), "短暂按键失联时归中停发");
        drive.Accept(Motion(3.38, 0, 0));
        var pressed = new Pad { Throttle = 20 };
        Require(drive.UpdateInput(At(3.381), true, false, pressed) &&
            !drive.MaySend(true, pressed), "按键恢复时禁止带油门接通");
        Require(drive.UpdateInput(At(3.384), true, false, default) &&
            drive.MaySend(true, default) && !drive.ResumePending, "短暂中断后回到旧中心并松手自动恢复");
        Require(!drive.IsFresh(At(3.631)), "250 毫秒样本超时");
        drive.UpdateInput(At(3.631), true, false, default);
        Require(drive.Stage == 3 && !drive.MaySend(false, new Pad()), "掉线归中与再回中门槛");
        var standby = Calibrated();
        standby.UpdateInput(At(3.321), true, false, default, wasLive: false);
        Require(!standby.UpdateInput(At(3.57), true, false, default, wasLive: false) &&
            standby.ResumePending && !standby.Recenter && !standby.MaySend(false, default), "待机 250 毫秒只停输出");
        standby.Accept(Motion(4.60, 15, 0), wasLive: false);
        Require(standby.UpdateInput(At(4.601), true, false, default, wasLive: false) &&
            !standby.MaySend(true, default), "短断流后手柄偏转禁止输出");
        standby.Accept(Motion(4.62, 0, 0), wasLive: false);
        foreach (var held in new[] { new Pad { Brake = 50 }, new Pad { Throttle = 50 }, new Pad { Buttons = 1 } })
        {
            Require(standby.UpdateInput(At(4.621), true, false, held, wasLive: false) &&
                !standby.MaySend(true, held), "短断流后按键或扳机按住禁止输出");
        }
        Require(standby.UpdateInput(At(4.623), true, false, default, wasLive: false) &&
            standby.MaySend(true, default) && !standby.ResumePending, "1.28 秒后回正松手自动就绪");

        var exact = Calibrated();
        exact.Accept(Motion(4.82, 0, 0), wasLive: false);
        Require(exact.UpdateInput(At(4.821), true, false, default, wasLive: false) &&
            exact.MaySend(true, default), "待机恰好 1.5 秒可复位");

        var longGap = Calibrated();
        longGap.Accept(Motion(4.821, 0, 0), wasLive: false);
        Require(longGap.UpdateInput(At(4.822), true, false, default, wasLive: false) &&
            longGap.Recenter && !longGap.MaySend(true, default), "待机超过 1.5 秒即使新帧到达仍手动回中");

        var live = Calibrated();
        live.Accept(Motion(3.57, 0, 0), wasLive: true);
        Require(live.UpdateInput(At(3.571), true, false, default) && live.Recenter &&
            !live.MaySend(true, default), "输出中 250 毫秒先恢复到新帧也必须手动回中");
        proof.Add("断流对比：输出中 250 毫秒即要求手动回中；待机短暂停发，回正、松开按钮和扳机可续用；超过 1.5 秒需手动回中。");
        TestPhysicalMotionAdapter(proof);
        proof.Add("控制：125 Hz 模拟时间戳无 60 Hz 丢弃，完整短转校准、带油门禁止接入、250 ms 超时断开通过。");
    }

    private sealed class MotionFixtureFeed : IPhysicalMotionFeed
    {
        internal readonly List<PhysicalMotionSample> Batch=[];
        internal bool Complete=true,Disposed;
        public string Name=>"合成六轴";
        public void Open(CancellationToken token){}
        public void Heartbeat(long now){}
        public void Check(){}
        public bool Drain(Action<PhysicalMotionSample> consume){foreach(var s in Batch)consume(s);Batch.Clear();return Complete;}
        public void Dispose()=>Disposed=true;
    }
    private static void TestPhysicalMotionAdapter(List<string> proof)
    {
        Require(MotionAxisMap.Identity.Valid&&new MotionAxisMap(2,-1,3).Valid&&!new MotionAxisMap(1,2,-3).Valid&&
            !new MotionAxisMap(1,1,3).Valid&&!new MotionAxisMap(int.MinValue,2,3).Valid,"物理轴只接受右手旋转");
        var rotated=new MotionAxisMap(2,-1,3).Apply(new Vec(2,3,4));
        Require(rotated.X==3&&rotated.Y==-2&&rotated.Z==4,"标准轴符号与位置");
        long start=Stopwatch.GetTimestamp(),now=start;long seq=0;
        var fixture=new MotionFixtureFeed();
        using var adapter=new PhysicalMotionAdapter(fixture,MotionAxisMap.Identity,()=>now);
        adapter.Open(CancellationToken.None);
        var legacy=new DriveSession();var physical=new DriveSession();
        long At(double s)=>start+(long)(Stopwatch.Frequency*s);
        void Feed(double time,double angle,double speed)
        {
            now=At(time);double radians=angle*Math.PI/180;
            var gyro=new Vec(4-14*speed,1,-2);var accel=new Vec(7600*Math.Cos(radians),7600*Math.Sin(radians),800);
            // This is a synthetic physical equivalence fixture, not inferred
            // hardware scales. Both motions represent the same known clock and
            // angular-velocity path in the reference estimator space.
            var canonical=new PhysicalMotionSample(now,++seq,1,Extensions.SourceHealth.Ready,
                gyro*(1.0/PhysicalMotionAdapter.LegacyGyroReference),accel*(PhysicalMotionAdapter.Gravity/PhysicalMotionAdapter.LegacyAccelReference));
            fixture.Batch.Add(canonical);Require(legacy.Accept(new Frame(now,gyro,accel)),"旧样本接受");
            int forwarded=0;Require(adapter.Drain(f=>{Require(physical.Accept(f),"物理样本接受");forwarded++;})&&forwarded==1,"真实 adapter 入口每帧一次");
        }
        Feed(0,0,0);legacy.StartCalibration(now,true);physical.StartCalibration(now,true);
        for(int i=1;i<=157;i++)Feed(i/125.0,0,0);
        legacy.CheckCalibration(At(1.26));physical.CheckCalibration(At(1.26));
        Require(legacy.Stage==2&&physical.Stage==2,"两种来源完整静置校准");
        for(int i=158;i<=410;i++)
        {
            double t=i/125.0,a=Math.Clamp((t-1.26)*60,0,60);Feed(t,a,a is >0 and <60?60:0);
            legacy.CheckCalibration(now);physical.CheckCalibration(now);
        }
        Require(legacy.Stage==3&&physical.Stage==3,"物理单位桥接后短转校准一致");
        Feed(3.32,0,0);legacy.Center(true,default);physical.Center(true,default);
        Require(legacy.MaySend(true,default)&&physical.MaySend(true,default),"回中门槛一致");
        for(int i=1;i<=125;i++)Feed(3.32+i/125.0,60*i/125.0,60);
        Require(Math.Abs(legacy.Angle-physical.Angle)<1e-6&&Math.Abs(physical.Angle)>30,"已知角速度与时间路径的积分等效");
        var t0=new PhysicalMotionSample(now+1,seq+1,1,Extensions.SourceHealth.Ready,new Vec(),new Vec(0,0,9.80665));
        Require(!PhysicalMotionAdapter.TryFrame(t0,MotionAxisMap.Identity,now,out _)&&
            !PhysicalMotionAdapter.TryFrame(t0 with{At=now,Health=Extensions.SourceHealth.Offline},MotionAxisMap.Identity,now,out _)&&
            !PhysicalMotionAdapter.TryFrame(t0 with{At=now,DegreesPerSecond=new Vec(double.NaN,0,0)},MotionAxisMap.Identity,now,out _)&&
            !PhysicalMotionAdapter.TryFrame(t0 with{At=now-Stopwatch.Frequency},MotionAxisMap.Identity,now,out _),"未来/离线/非有限/过期物理帧拒绝");
        now+=Stopwatch.Frequency/100;fixture.Batch.Add(t0);fixture.Batch.Add(t0 with{At=t0.At+1,Sequence=t0.Sequence+1,Epoch=2});
        int rejected=0;Require(!adapter.Drain(f=>rejected++)&&rejected==0,"跨连接代断流：整个批次拒绝，不送入控制");
        Require(!adapter.Drain(f=>rejected++)&&rejected==0,"故障后不自动复用旧流");
        adapter.Dispose();Require(fixture.Disposed,"关闭适配器释放来源");
        proof.Add("多品牌体感合同：右手轴与物理单位、旧参考估计器125 Hz等效校准/积分/回中、过期/跨代拒绝、来源释放；只合成验证，未接入新品牌。");
    }

    private static void TestShutdown(List<string> proof)
    {
        var calls = new List<string>();
        var result = Engine.Shutdown(() => { calls.Add("neutral"); return true; },
            () => calls.Add("service"), () => calls.Add("release"));
        Require(result.Neutral && result.Service && result.Released &&
            calls.SequenceEqual(["neutral", "service", "release"]), "正常退出顺序");
        calls.Clear();
        result = Engine.Shutdown(() => { calls.Add("neutral"); return false; },
            () => { calls.Add("service"); throw new InvalidOperationException("模拟停服务失败"); },
            () => calls.Add("release"));
        Require(!result.Neutral && !result.Service && result.Released &&
            result.Detail.Contains("模拟停服务失败") && calls.SequenceEqual(["neutral", "service", "release"]),
            "停服务失败时仍释放，并如实显示");
        proof.Add("退出：模拟控制链路验证先回中、再停服务、最后释放。回中或停服务失败有独立结果，仍尝试释放。");
    }
}
