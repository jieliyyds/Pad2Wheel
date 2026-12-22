using G7Probe;
using System.Diagnostics;
using System.Runtime.InteropServices;
#if WINDOWS
using System.Windows;
#endif

namespace G7Pro;

// Experimental: only SDL's exact native model identification + confirmed wireless transport.
// Other pads and generic XInput interfaces never supply motion for this route.
internal sealed class FlydigiMotionSource : IMotionSource
{
    public string Name => "飞智体感（原装 2.4G 接收器）";
    internal Target Model { get; private set; }
    internal ushort Vendor { get; private set; }
    internal ushort Product { get; private set; }
    internal enum Target { Unsupported, Direwolf4, Vader5Pro }
    internal static string ModelName(Target model) => model switch
    {
        Target.Direwolf4 => "飞智冰原狼 4",
        Target.Vader5Pro => "飞智黑武士 5 Pro",
        _ => "未确认型号"
    };
    internal IPedalSource Triggers { get; }
    internal IButtonSource Keys { get; }
    public FlydigiMotionSource() { Triggers = new Pedals(this); Keys = new Buttons(this); }

    const uint Gamepads = 0x2000, SensorEvent = 0x659;
    const int Accel = 1, Gyro = 2;
    const string TestGuid = "03000000b40400001224000000006822";
    nint pad;
    uint id;
    JoystickGuid identity;
    bool initialized;
    ulong epochNs, lastPairNs, pairingNs;
    long epoch, lastReceived, checkDevices;
    Vec rate, gravity;
    bool gotRate, gotGravity;
    readonly SdlEvent[] events = new SdlEvent[128];
    readonly List<Frame> ready = new(128);
    static readonly int[] KeysSDL = [0,1,2,3,9,10,6,4,7,8,11,12,13,14];

    // Pinned SDL 3.5.2 has a 16-byte GUID. For HIDAPI the final two bytes contain
    // the backend signature and the controller kind assigned after native model handshake.
    // Do not trust a USB descriptor, a translated display name, or an added gamepad mapping.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct JoystickGuid(ulong lo, ulong hi)
    {
        readonly ulong low = lo, high = hi;
        internal ushort Bus => (ushort)low;
        internal ushort Vendor => (ushort)(low >> 32);
        internal ushort Product => (ushort)high;
        internal byte Driver => (byte)(high >> 48);
        internal byte Model => (byte)(high >> 56);
        internal bool SameAs(JoystickGuid other) => low==other.low && high==other.high;
        internal string Hex => Convert.ToHexString(BitConverter.GetBytes(low)) +
                               Convert.ToHexString(BitConverter.GetBytes(high));
    }

    internal static Target Identify(JoystickGuid guid)
    {
        // SDL preview-3.5.2: USB bus 0x03, HIDAPI signature 'h'.
        // Handshake IDs 132 and 130 are converted to GUID model bytes 34 and 21.
        if(guid.Bus!=3 || guid.Driver!=(byte)'h') return Target.Unsupported;
        return (guid.Vendor, guid.Product, guid.Model) switch
        {
            (0x04b4, 0x2412, 34) => Target.Direwolf4, // upstream legacy Flydigi endpoint, not generic XInput
            (0x37d7, 0x2401, 21) => Target.Vader5Pro, // upstream V2 Vader-family controller identification
            _ => Target.Unsupported
        };
    }

    static bool IsTarget(JoystickGuid guid) => Identify(guid)!=Target.Unsupported;

    readonly record struct Candidate(uint Id, JoystickGuid Guid);
    static Candidate Unique(IEnumerable<Candidate> candidates)
    {
        Candidate exact = default;
        foreach (var c in candidates)
        {
            if(c.Id==0 || !IsTarget(c.Guid) || c.Id==exact.Id) continue;
            if(exact.Id!=0) throw new UserIssue("检测到多个受支持的飞智设备，未自动选择。请只保留一只后重试。");
            exact=c;
        }
        return exact;
    }

    // The standard HIDAPI controls in SDL_gamepad.c. This is process-local and is
    // only ever used for an exact native GUID when SDL has no mapping at all.
    const string StandardMapping = "a:b0,b:b1,x:b2,y:b3,back:b4,guide:b5,start:b6,leftstick:b7,rightstick:b8," +
        "leftshoulder:b9,rightshoulder:b10,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2," +
        "leftx:a0,lefty:a1,rightx:a2,righty:a3,lefttrigger:a4,righttrigger:a5,";

    static string MappingFor(JoystickGuid guid) => IsTarget(guid)
        ? guid.Hex.ToLowerInvariant()+","+(Identify(guid)==Target.Direwolf4?"Flydigi Direwolf 4":"Flydigi Vader 5 Pro")+","+StandardMapping
        : throw new InvalidOperationException("Refusing to map an unverified SDL endpoint.");

    internal static byte Trigger(short x) => (byte)((Math.Max(0,(int)x)*255+16383)/32767);
    internal static Frame ConvertFrame(long ticks, Vec gyro, Vec accel) =>
        // Existing calibration uses raw-like input thresholds, not SI: 16 units/degree/s, 2048/g.
        new(ticks, gyro * (16.0 * 180.0 / Math.PI), accel * (2048.0 / 9.80665));
    static void OnUI(Action action)
    {
#if WINDOWS
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) throw new UserIssue("窗口已关闭，请重新启动后再连接。");
        if (dispatcher.CheckAccess()) action(); else dispatcher.Invoke(action);
#else
        // The cross-platform source fixture may exercise protocol-independent rules, but
        // it cannot accidentally initialize the Windows HIDAPI runtime.
        throw new PlatformNotSupportedException("The native Flydigi receiver requires the Windows desktop.");
#endif
    }

    public void Open(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try {
            Init();
            Candidate selected=DiscoverWithRetry(ms=>Discover(ms,token), ()=>
            {
                token.ThrowIfCancellationRequested();
                ShutdownSdl();
                Init();
            });
            if (selected.Id == 0) throw new UserIssue("未识别到受支持的飞智接收器体感接口。仅有 Xbox 按键不代表有体感。若使用黑武士 5 Pro，请对照随附说明检查飞智空间站的第三方映射授权；本程序不会替你开。");
            id=selected.Id; identity=selected.Guid;
            Model=Identify(selected.Guid); Vendor=selected.Guid.Vendor; Product=selected.Guid.Product;
            if (S.IsGamepad(id)==0 && S.AddMapping(MappingFor(selected.Guid))<0)
                throw new UserIssue("已识别飞智手柄，但 SDL 无法建立该接收器的按键映射。未启用输出。");
            pad=S.OpenPad(id);
            if (pad==0) throw new UserIssue("找到飞智手柄，但无法打开。未启用输出。");
            if (!identity.SameAs(S.GuidForId(id)))
                throw new UserIssue("打开时手柄已断开或更换，未启用输出。");
            if (S.Connection(pad)!=2) throw new UserIssue("发现飞智手柄，但没有确认是无线接收器连接。本实验仅支持原装 2.4G 接收器。");
            if (S.HasAxis(pad,4)==0 || S.HasAxis(pad,5)==0)
                throw new UserIssue("已发现接收器，但同一设备未提供完整的 LT/RT；未启用输出。");
            if (S.HasSensor(pad,Gyro)==0 || S.HasSensor(pad,Accel)==0) throw new UserIssue("已发现手柄，但当前接口未提供陀螺仪和加速度计，请不要把按键响应当作体感。");
            if (S.EnableSensor(pad,Gyro,1)==0 || S.EnableSensor(pad,Accel,1)==0) throw new UserIssue("传感器已识别，但无法开始读取。若空间站或其他手柄工具在用，请关闭后重试。");
            epochNs = S.TicksNS(); epoch = Stopwatch.GetTimestamp();
            var evidence=new StreamEvidence();
            var deadline=Stopwatch.StartNew();
            while (deadline.ElapsedMilliseconds < 3000) {
                token.ThrowIfCancellationRequested();
                if(S.Connected(pad)==0) throw new UserIssue("接收器在启动时断开，未启用输出。");
                if(!ReadBatch(true)) evidence=default;
                else foreach(var frame in ready)
                    if(evidence.Add(frame)) { EnsureIdentity(); ready.Clear(); return; }
                token.WaitHandle.WaitOne(5);
            }
            throw new UserIssue("已找到传感器，但没有收到可用的实时六轴数据。如果空间站正在占用手柄，退出后再试。");
        } catch(Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {
            throw new UserIssue("无法载入配套 SDL3.dll：请完整解压 Windows x64 实验包。");
        }
    }

    void Init()
    {
        OnUI(() => {
            if(S.GetVersion()!=3005002) throw new UserIssue("缺少实验版配套 SDL 3.5.2，请完整解压测试包。");
            // Exercise the native by-value x64 ABI, even on a runner without a receiver.
            if(!IsTarget(S.StringToGuid(TestGuid)))
                throw new UserIssue("无法确认 SDL 的手柄身份结构，未启用输出。");
            // These hints live only in this opt-in app process; neither the vendor's
            // third-party permission nor the Windows driver is changed. The explicit
            // Flydigi hint overrides the HIDAPI default for just its own native driver.
            if(S.SetHint("SDL_JOYSTICK_HIDAPI","0",2)==0 ||
               S.SetHint("SDL_JOYSTICK_HIDAPI_FLYDIGI","1",2)==0 ||
               S.SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS","1",2)==0)
                throw new UserIssue("无法配置隔离的飞智输入会话，未启用输出。");
            if(S.Init(Gamepads)==0) throw new UserIssue("飞智输入模块未能启动。");
            initialized=true;
        });
    }

    static Candidate DiscoverWithRetry(Func<int,Candidate> discover, Action reopen)
    {
        Candidate found=discover(1600);
        if(found.Id!=0) return found;
        // The V1 HID endpoint obtains model information during initialization.
        // If it was cold/asleep, one bounded reopen can re-run that handshake.
        // No vendor or OS setting is changed by the retry.
        reopen();
        return discover(3100);
    }

    Candidate Discover(int timeoutMs, CancellationToken token)
    {
        var watch=Stopwatch.StartNew();
        do
        {
            token.ThrowIfCancellationRequested();
            S.Update();
            Candidate found=Find();
            if(found.Id!=0) return found;
            token.WaitHandle.WaitOne(40);
        } while(watch.ElapsedMilliseconds<timeoutMs);
        return default;
    }

    Candidate Find()
    {
        // Enumerate joystick handles before SDL's input-mapping filter. USB/HID path
        // and any serial are neither needed nor output.
        nint list=S.Joysticks(out int count);
        if(list==0) return default;
        try
        {
            var devices=new Candidate[count];
            for(int i=0;i<count;i++)
            {
                uint candidate=unchecked((uint)Marshal.ReadInt32(list,i*4));
                devices[i]=new(candidate,S.GuidForId(candidate));
            }
            return Unique(devices);
        }
        finally { S.Free(list); }
    }

    struct StreamEvidence
    {
        long first, prior;
        int count;
        internal bool Add(Frame frame)
        {
            // Four continuous distinct packets with plausible gravity, not a cached
            // point. A stationary gyro can legitimately be zero before calibration.
            if(frame.At==0 || frame.Accel.Length is < 1024 or > 4096 ||
                !double.IsFinite(frame.Accel.Length) || !double.IsFinite(frame.Gyro.Length) ||
                frame.Gyro.Length>64_000)
            {
                this=default;
                return false;
            }
            if(count!=0 && (frame.At<=prior || Frame.Seconds(frame.At,prior)>0.15))
            {
                this=default;
                return false;
            }
            if(count==0) first=frame.At;
            prior=frame.At;
            return ++count>=4 && Frame.Seconds(prior,first)>=0.025;
        }
    }

    public void Heartbeat(long now) { S.Update(); }
    public void Check()
    {
        long now=Stopwatch.GetTimestamp();
        EnsureIdentity();
        if(checkDevices==0 || Frame.Seconds(now,checkDevices)>=1) {
            checkDevices=now;
            var found=Find();
            if(found.Id!=id || !identity.SameAs(found.Guid))
                throw new UserIssue("飞智接收器已断开或更换，方向盘停止输出。请重新启动。");
        }
    }
    void EnsureIdentity()
    {
        if(S.Connected(pad)==0 || S.Connection(pad)!=2 || !identity.SameAs(S.GuidForId(id)))
            throw new UserIssue("飞智接收器已断开、重新配对或更换模式，已停止输出。重连后请重新校准。");
    }

    public bool Drain(Action<Frame> consume) {
        if(!ReadBatch()) return false;
        foreach(var sample in ready) consume(sample);
        return true;
    }
    unsafe bool ReadBatch(bool update=false)
    {
        ready.Clear();
        if(update) S.Update();
        bool good=true;
        int taken=0;
        fixed(SdlEvent* ptr=events) {
            for(;;) {
                // This experimental adapter is the sole SDL consumer in Pad2Wheel. Do not touch non-controller event ranges.
                int n=S.Peep((nint)ptr,events.Length,2,0x600,0x6ff);
                if(n<0) throw new UserIssue("读取飞智输入时发生错误，已停止输出。");
                if(n==0) break;
                taken+=n;
                if(taken>4096) { S.Flush(0x600,0x6ff); good=false; break; }
                for(int i=0;i<n;i++) {
                    ref var e=ref events[i];
                    if(e.Type!=SensorEvent || e.Id!=id || e.Sensor is not (Gyro or Accel)) continue;
                    if(!AppendEvent(e,Stopwatch.GetTimestamp())) good=false;
                }
                if(n<events.Length) break;
            }
        }
        if(!good) { ready.Clear(); ResetPairing(); }
        return good;
    }

    void ResetPairing()
    {
        pairingNs=0;
        gotRate=gotGravity=false;
    }

    bool RejectSensor()
    {
        ResetPairing();
        return false;
    }

    bool AppendEvent(SdlEvent e,long now)
    {
        if(e.Stamp==0 || e.Stamp < lastPairNs || e.Stamp < pairingNs ||
            !float.IsFinite(e.X) || !float.IsFinite(e.Y) || !float.IsFinite(e.Z)) return RejectSensor();
        if(e.Stamp==lastPairNs) return true;

        // Pinned upstream synthesizes sensor_timestamp from SDL_GetTicksNS; gyro/accel from a packet share it.
        // Check each half before caching it. A late/invalid second half invalidates the first one too.
        double delta=e.Stamp>=epochNs ? (double)(e.Stamp-epochNs) : -(double)(epochNs-e.Stamp);
        long ticks=epoch+(long)(delta*(Stopwatch.Frequency/1e9));
        double age=Frame.Seconds(now,ticks);
        if(age >= Steering.Timeout || age < -0.002 || (lastReceived!=0 && ticks<=lastReceived)) return RejectSensor();

        if(e.Stamp!=pairingNs) { ResetPairing(); pairingNs=e.Stamp; }
        Vec v=new(e.X,e.Y,e.Z);
        if(e.Sensor==Gyro) { rate=v; gotRate=true; } else { gravity=v; gotGravity=true; }
        if(!gotRate || !gotGravity) return true;

        var frame=ConvertFrame(ticks,rate,gravity);
        if(!SafeFrame(frame)) return RejectSensor();
        lastPairNs=e.Stamp;
        lastReceived=ticks;
        ready.Add(frame);
        ResetPairing();
        return true;
    }
    static bool SafeFrame(Frame sample) =>
        sample.Accel.Length is >= 512 and <= 6144 && sample.Gyro.Length <= 64_000;
    bool Online => pad!=0 && S.Connected(pad)!=0 && lastReceived!=0 && Frame.Seconds(Stopwatch.GetTimestamp(),lastReceived) < Steering.Timeout;
    sealed class Pedals(FlydigiMotionSource p) : IPedalSource {
        public string Name => "飞智接收器扳机";
        public void Open() { }
        public PedalReading Read(long now) => p.Online
            ? new(true,false,Trigger(S.Axis(p.pad,5)),Trigger(S.Axis(p.pad,4))) : new(false,false,0,0);
    }
    sealed class Buttons(FlydigiMotionSource p) : IButtonSource {
        public string Name => "飞智接收器按键";
        public void Open() { }
        public ButtonReading Read(long now) {
            if(!p.Online) return new(false,false,0);
            uint mask=0;
            for(int i=0;i<KeysSDL.Length;i++) if(S.Button(p.pad,KeysSDL[i])!=0) mask|=1u<<i;
            return new(true,false,mask);
        }
    }
    public void Dispose() {
        if(pad!=0) {
            if(S.HasSensor(pad,Gyro)!=0) S.EnableSensor(pad,Gyro,0);
            if(S.HasSensor(pad,Accel)!=0) S.EnableSensor(pad,Accel,0);
            S.ClosePad(pad); pad=0;
        }
        ShutdownSdl();
    }

    void ShutdownSdl()
    {
        if(!initialized) return;
        initialized=false;
#if WINDOWS
        var dispatcher=Application.Current?.Dispatcher;
        if(dispatcher!=null && !dispatcher.HasShutdownStarted)
        {
            if(dispatcher.CheckAccess()) S.Quit(); else dispatcher.Invoke(S.Quit);
        }
#endif
    }

    // Regression through the actual packet combiner and the game's own calibration/steering.
    // This is synthetic input to a private, standalone source object: no drivers, DLLs or hardware opened.
    internal static void VerifySynthetic() {
        static void Assert(bool ok,string why) { if(!ok) throw new InvalidOperationException("Flydigi regression: "+why); }
        static JoystickGuid Guid(ushort vid,ushort pid,byte driver=(byte)'h',byte model=34,ushort bus=3)
            => new((ulong)vid<<32 | bus,(ulong)model<<56 | (ulong)driver<<48 | pid);
        var shared=Guid(0x04b4,0x2412);
        Assert(Marshal.SizeOf<JoystickGuid>()==16 &&
            string.Equals(shared.Hex,TestGuid,StringComparison.OrdinalIgnoreCase),"pinned SDL GUID layout");
        var vader=Guid(0x37d7,0x2401,model:21);
        Assert(Identify(shared)==Target.Direwolf4 && Identify(vader)==Target.Vader5Pro &&
            !IsTarget(Guid(0x37d7,0x2401,model:34)) && !IsTarget(Guid(0x04b4,0x2412,model:21)),
            "exact upstream model and backend share only the verified transport families");
        Assert(!IsTarget(Guid(0x04b4,0x2412,model:0)) && !IsTarget(Guid(0x04b4,0x2412,model:33)) &&
            !IsTarget(Guid(0x37d7,0x2414)) && !IsTarget(Guid(0x37d7,0x2601)) &&
            !IsTarget(Guid(0x045e,0x028e)) && !IsTarget(Guid(0x04b4,0x2412,driver:(byte)'x')) &&
            !IsTarget(Guid(0x04b4,0x2412,bus:5)),"reject shared PID, speculative IDs, Xbox, and Bluetooth");
        Assert(Unique([new Candidate(1,Guid(0x045e,0x028e)),new Candidate(2,shared),new Candidate(2,shared)]).Id==2,
            "raw joystick selected with exact identity even without a gamepad mapping; duplicate IDs are not another receiver");
        Assert(Unique([new Candidate(1,Guid(0x045e,0x028e)),new Candidate(2,Guid(0x04b4,0x2412,model:0))]).Id==0,
            "button-only interface cannot be selected");
        bool ambiguous=false;
        try { Unique([new Candidate(1,shared),new Candidate(2,vader)]); }
        catch(UserIssue) { ambiguous=true; }
        Assert(ambiguous,"different SDL instance IDs cannot be silently selected");
        Assert(MappingFor(shared).StartsWith(TestGuid+",Flydigi Direwolf 4,",StringComparison.Ordinal),
            "fallback maps only the exact native GUID");
        Assert(!vader.SameAs(shared) && shared.SameAs(Guid(0x04b4,0x2412)),
            "changing receiver model invalidates the exact identity signature");
        Assert(!SafeFrame(new Frame(1,new Vec(),new Vec())) &&
            !SafeFrame(new Frame(1,new Vec(double.NaN,0,0),new Vec(0,2048,0))) &&
            SafeFrame(new Frame(1,new Vec(0,0,25),new Vec(0,2048,0))),
            "invalid six-axis data cannot become a fresh steering frame");
        Assert(MappingFor(vader).Contains(",Flydigi Vader 5 Pro,",StringComparison.Ordinal),"Vader maps onboard controls via its own SDL instance");
        var attempts=new List<int>();
        int rescans=0;
        Candidate Reopened(int ms) { attempts.Add(ms); return rescans==0 ? default : new Candidate(2,shared); }
        Assert(DiscoverWithRetry(Reopened,()=>rescans++).Id==2 && rescans==1 && attempts.SequenceEqual([1600,3100]),
            "cold receiver may appear after one reopened SDL session");
        attempts.Clear();
        Assert(DiscoverWithRetry(Reopened,()=>rescans++).Id==2 && rescans==1 && attempts.SequenceEqual([1600]),
            "recognized receiver never restarts the native session");
        attempts.Clear();
        Assert(DiscoverWithRetry(ms=>{ attempts.Add(ms); return default; },()=>rescans++).Id==0 &&
            rescans==2 && attempts.SequenceEqual([1600,3100]),"absent receiver fails without an unbounded scan");
        var evidence=new StreamEvidence();
        long t=Stopwatch.Frequency; long interval=t/100;
        Frame Gravity(int step) => new(t+step*interval,new Vec(),new Vec(0,2048,0));
        Assert(!evidence.Add(Gravity(0)) && !evidence.Add(Gravity(1)) && !evidence.Add(Gravity(1)) &&
            !evidence.Add(Gravity(2)) && !evidence.Add(Gravity(50)),"single/cached stale/gapped startup data is not accepted");
        Assert(!evidence.Add(new Frame(t+51*interval,new Vec(),new Vec(0,0,0))),"buttons-only/all-zero data cannot start");
        Assert(!evidence.Add(Gravity(52)) && !evidence.Add(Gravity(53)) && !evidence.Add(Gravity(54)) &&
            evidence.Add(Gravity(55)),"continuous paired six-axis packets start, including legitimate stationary gyro");
        Assert(Trigger(-2)==0 && Trigger(0)==0 && Trigger(16384)==128 && Trigger(32767)==255,"trigger range");
        var p=new FlydigiMotionSource { epochNs=1_000_000_000, epoch=Stopwatch.Frequency*2 };
        long tick=0;
        Frame Step(double angle,double dps) {
            tick+=10_000_000; ulong stamp=p.epochNs+(ulong)tick;
            long now=p.epoch+(long)(tick*1e-9*Stopwatch.Frequency);
            double a=angle*(Math.PI/180);
            var g=new SdlEvent {Stamp=stamp,Sensor=Gyro,Z=(float)(dps*(Math.PI/180))};
            var v=new SdlEvent {Stamp=stamp,Sensor=Accel,X=(float)(-9.80665*Math.Sin(a)),Y=(float)(9.80665*Math.Cos(a))};
            p.ready.Clear(); Assert(p.AppendEvent(g,now) && p.ready.Count==0,"half packet is not a frame");
            Assert(p.AppendEvent(v,now) && p.ready.Count==1,"new matched packet");
            Assert(p.AppendEvent(v,now) && p.ready.Count==1,"repeated timestamp not counted");
            return p.ready[0];
        }
        var rest=new List<Frame>();
        for(int i=0;i<100;i++) rest.Add(Step(0,0));
        var turn=new List<Frame>();
        for(int i=0;i<=200;i++) turn.Add(Step(60.0*i/200,30));
        for(int i=0;i<60;i++) turn.Add(Step(60,0));
        var calibration=Calibration.FromShortTurn(rest,turn);
        Assert(calibration!=null,"real handheld calibration");
        var steering=new Steering(calibration); Assert(steering.Center(Step(0,0)),"center");
        for(int i=1;i<=100;i++) steering.Update(Step(i*0.6,60));
        Assert(steering.Centered && steering.Angle>55 && steering.Angle<65 && steering.Output(360)>0.29,"forward");
        for(int i=1;i<=200;i++) steering.Update(Step(60-i*0.6,-60));
        Assert(steering.Centered && steering.Angle < -55 && steering.Angle > -65 && steering.Output(360)<-0.29,"reverse");
        Assert(!p.AppendEvent(new SdlEvent {Stamp=p.lastPairNs-1,Sensor=Gyro},p.lastReceived),"out-of-order rejected");
        ulong bad=p.lastPairNs+10_000_000;
        long freshAt=p.lastReceived+Stopwatch.Frequency/100;
        long staleAt=freshAt+Stopwatch.Frequency;
        var gyro=new SdlEvent {Stamp=bad,Sensor=Gyro};
        var accel=new SdlEvent {Stamp=bad,Sensor=Accel,Y=9.8f};
        p.ready.Clear();
        Assert(!p.AppendEvent(gyro,staleAt) && p.ready.Count==0,"stale first half rejected");
        Assert(p.AppendEvent(gyro,freshAt) && p.ready.Count==0 &&
          !p.AppendEvent(accel,staleAt) && p.ready.Count==0,"stale second half discards buffered first half");
        Assert(p.AppendEvent(accel,freshAt) && p.ready.Count==0,"discarded half cannot be replayed");
        gyro.X=float.NaN;
        Assert(!p.AppendEvent(gyro,freshAt),"nonfinite rejected");
        var end=Step(-60,0); steering.Update(new Frame(end.At+Stopwatch.Frequency, end.Gyro,end.Accel));
        Assert(!steering.Centered && steering.Output(360)==0,"loss neutralizes output");
        Assert(!p.Triggers.Read(0).Connected && !p.Keys.Read(0).Connected,"no device -> no phantom controls");
    }
    [StructLayout(LayoutKind.Explicit,Size=128)]
    struct SdlEvent {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(16)] public uint Id;
        [FieldOffset(20)] public int Sensor;
        [FieldOffset(24)] public float X;
        [FieldOffset(28)] public float Y;
        [FieldOffset(32)] public float Z;
        [FieldOffset(40)] public ulong Stamp;
    }
    // Restrict native loading to the app directory (plus Windows system DLLs for system dependencies).
    static class S {
        [DllImport("SDL3.dll",EntryPoint="SDL_GetVersion",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern int GetVersion();
        [DllImport("SDL3.dll",EntryPoint="SDL_InitSubSystem",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte Init(uint flags);
        [DllImport("SDL3.dll",EntryPoint="SDL_Quit",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern void Quit();
        [DllImport("SDL3.dll",EntryPoint="SDL_SetHintWithPriority",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string key,[MarshalAs(UnmanagedType.LPUTF8Str)] string value,int priority);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetJoysticks",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern nint Joysticks(out int count);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetJoystickGUIDForID",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern JoystickGuid GuidForId(uint id);
        [DllImport("SDL3.dll",EntryPoint="SDL_StringToGUID",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern JoystickGuid StringToGuid([MarshalAs(UnmanagedType.LPUTF8Str)] string hex);
        [DllImport("SDL3.dll",EntryPoint="SDL_IsGamepad",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte IsGamepad(uint id);
        [DllImport("SDL3.dll",EntryPoint="SDL_AddGamepadMapping",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern int AddMapping([MarshalAs(UnmanagedType.LPUTF8Str)] string mapping);
        [DllImport("SDL3.dll",EntryPoint="SDL_free",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern void Free(nint addr);
        [DllImport("SDL3.dll",EntryPoint="SDL_OpenGamepad",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern nint OpenPad(uint id);
        [DllImport("SDL3.dll",EntryPoint="SDL_CloseGamepad",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern void ClosePad(nint pad);
        [DllImport("SDL3.dll",EntryPoint="SDL_GamepadConnected",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte Connected(nint pad);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepadConnectionState",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern int Connection(nint pad);
        [DllImport("SDL3.dll",EntryPoint="SDL_GamepadHasSensor",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte HasSensor(nint pad,int sensor);
        [DllImport("SDL3.dll",EntryPoint="SDL_SetGamepadSensorEnabled",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte EnableSensor(nint pad,int sensor,byte enabled);
        [DllImport("SDL3.dll",EntryPoint="SDL_UpdateGamepads",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern void Update();
        [DllImport("SDL3.dll",EntryPoint="SDL_PeepEvents",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern int Peep(nint data,int count,int action,uint low,uint high);
        [DllImport("SDL3.dll",EntryPoint="SDL_FlushEvents",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern void Flush(uint low,uint high);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetTicksNS",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern ulong TicksNS();
        [DllImport("SDL3.dll",EntryPoint="SDL_GamepadHasAxis",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte HasAxis(nint pad,int axis);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepadAxis",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern short Axis(nint pad,int axis);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepadButton",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte Button(nint pad,int button);
    }
}
