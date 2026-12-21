using G7Probe;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace G7Pro;

// Experimental: only SDL's exact native model identification + confirmed wireless transport.
// Other pads and generic XInput interfaces never supply motion for this route.
internal sealed class FlydigiDirewolf4MotionSource : IMotionSource
{
    public string Name => "飞智冰原狼 4（2.4G 接收器 · 实验）";
    internal IPedalSource Triggers { get; }
    internal IButtonSource Keys { get; }
    public FlydigiDirewolf4MotionSource() { Triggers = new Pedals(this); Keys = new Buttons(this); }

    const uint Gamepads = 0x2000, SensorEvent = 0x659;
    const int Accel = 1, Gyro = 2;
    nint pad;
    uint id;
    bool initialized;
    ulong epochNs, lastPairNs, pairingNs;
    long epoch, lastReceived, checkDevices;
    Vec rate, gravity;
    bool gotRate, gotGravity;
    readonly SdlEvent[] events = new SdlEvent[128];
    readonly List<Frame> ready = new(128);
    static readonly int[] KeysSDL = [0,1,2,3,9,10,6,4,7,8,11,12,13,14];

    internal static bool IsTarget(ushort vendor, ushort product, string name) =>
        ((vendor == 0x04b4 && product == 0x2412) || (vendor == 0x37d7 && product is 0x2401 or 0x2501 or 0x2502))
        && string.Equals(name, "Flydigi Direwolf 4", StringComparison.OrdinalIgnoreCase);
    internal static byte Trigger(short x) => (byte)((Math.Max(0,(int)x)*255+16383)/32767);
    internal static Frame ConvertFrame(long ticks, Vec gyro, Vec accel) =>
        // Existing calibration uses raw-like input thresholds, not SI: 16 units/degree/s, 2048/g.
        new(ticks, gyro * (16.0 * 180.0 / Math.PI), accel * (2048.0 / 9.80665));
    static void OnUI(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) throw new UserIssue("窗口已关闭，请重新启动后再连接。");
        if (dispatcher.CheckAccess()) action(); else dispatcher.Invoke(action);
    }

    public void Open(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try {
            OnUI(() => {
                if (S.GetVersion() != 3005002) throw new UserIssue("缺少实验版配套 SDL 3.5.2，请完整解压测试包。");
                S.SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS","1");
                S.SetHint("SDL_JOYSTICK_HIDAPI_FLYDIGI","1");
                if (S.Init(Gamepads)==0) throw new UserIssue("飞智输入模块未能启动。请关闭其他正在占用此手柄的程序后重试。");
                initialized = true;
            });
            var deadline = Stopwatch.StartNew();
            while (id == 0 && deadline.ElapsedMilliseconds < 3000) {
                token.ThrowIfCancellationRequested(); S.Update(); id = Find(); if (id==0) token.WaitHandle.WaitOne(40);
            }
            if (id == 0) throw new UserIssue("未识别到冰原狼 4。请用原装 2.4G 接收器连接并唤醒手柄；仅有通用手柄按键不能证实体感可读。");
            pad = S.OpenPad(id);
            if (pad == 0) throw new UserIssue("找到冰原狼 4，但无法打开。若飞智空间站正在占用它，请退出后再试。");
            if (S.Connection(pad)!=2) throw new UserIssue("发现冰原狼 4，但没有确认是无线接收器连接。本实验仅支持原装 2.4G 接收器。");
            if (S.HasSensor(pad,Gyro)==0 || S.HasSensor(pad,Accel)==0) throw new UserIssue("已发现手柄，但当前接口未提供陀螺仪和加速度计，请不要把按键响应当作体感。");
            if (S.EnableSensor(pad,Gyro,1)==0 || S.EnableSensor(pad,Accel,1)==0) throw new UserIssue("传感器已识别，但无法开始读取。若空间站或其他手柄工具在用，请关闭后重试。");
            epochNs = S.TicksNS(); epoch = Stopwatch.GetTimestamp();
            deadline.Restart();
            while (deadline.ElapsedMilliseconds < 3000) {
                token.ThrowIfCancellationRequested(); bool valid = ReadBatch(true);
                if (valid && ready.Any(f => f.Accel.Length > 300 && f.Accel.Length < 6000)) { ready.Clear(); return; }
                token.WaitHandle.WaitOne(5);
            }
            throw new UserIssue("已找到传感器，但没有收到可用的实时六轴数据。如果空间站正在占用手柄，退出后再试。");
        } catch(Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {
            throw new UserIssue("无法载入配套 SDL3.dll：请完整解压 Windows x64 实验包。");
        }
    }

    uint Find()
    {
        nint ids=S.Pads(out int n);
        if (ids==0) return 0;
        try {
            uint found=0;
            for(int i=0;i<n;i++){
                uint candidate=unchecked((uint)Marshal.ReadInt32(ids,i*4));
                if(!IsTarget(S.Vendor(candidate),S.Product(candidate),Marshal.PtrToStringUTF8(S.Name(candidate)))) continue;
                if(found!=0) throw new UserIssue("检测到多只冰原狼 4。为避免串设备，请只保留要使用的那一只再启动。");
                found=candidate;
            }
            return found;
        } finally { S.Free(ids); }
    }

    public void Heartbeat(long now) { S.Update(); }
    public void Check()
    {
        long now=Stopwatch.GetTimestamp();
        if(S.Connected(pad)==0) throw new UserIssue("冰原狼 4 已断开，方向盘停止输出。重新连接后请再次启动。");
        if(checkDevices==0 || Frame.Seconds(now,checkDevices)>=1) {
            checkDevices=now;
            if(Find()!=id) throw new UserIssue("冰原狼 4 已断开或更换，方向盘停止输出。请重新启动。");
        }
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

        lastPairNs=e.Stamp;
        lastReceived=ticks;
        ready.Add(ConvertFrame(ticks,rate,gravity));
        ResetPairing();
        return true;
    }
    bool Online => pad!=0 && S.Connected(pad)!=0 && lastReceived!=0 && Frame.Seconds(Stopwatch.GetTimestamp(),lastReceived) < Steering.Timeout;
    sealed class Pedals(FlydigiDirewolf4MotionSource p) : IPedalSource {
        public string Name => "冰原狼 4 扳机";
        public void Open() { }
        public PedalReading Read(long now) => p.Online
            ? new(true,false,Trigger(S.Axis(p.pad,5)),Trigger(S.Axis(p.pad,4))) : new(false,false,0,0);
    }
    sealed class Buttons(FlydigiDirewolf4MotionSource p) : IButtonSource {
        public string Name => "冰原狼 4 按键";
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
        if(initialized) {
            initialized=false;
            var d=Application.Current?.Dispatcher;
            if(d!=null && !d.HasShutdownStarted) { if(d.CheckAccess()) S.Quit(); else d.Invoke(S.Quit); }
        }
    }
    // Regression through the actual packet combiner and the game's own calibration/steering.
    // This is synthetic input to a private, standalone source object: no drivers, DLLs or hardware opened.
    internal static void VerifySynthetic() {
        static void Assert(bool ok,string why) { if(!ok) throw new InvalidOperationException("Flydigi regression: "+why); }
        Assert(IsTarget(0x04b4,0x2412,"Flydigi Direwolf 4") &&
          !IsTarget(0x04b4,0x2412,"Flydigi Direwolf 3") && !IsTarget(0x045e,0x028e,"Flydigi Direwolf 4"),"exact model identity");
        Assert(Trigger(-2)==0 && Trigger(0)==0 && Trigger(16384)==128 && Trigger(32767)==255,"trigger range");
        var p=new FlydigiDirewolf4MotionSource { epochNs=1_000_000_000, epoch=Stopwatch.Frequency*2 };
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
        [DllImport("SDL3.dll",EntryPoint="SDL_SetHint",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte SetHint([MarshalAs(UnmanagedType.LPUTF8Str)] string key,[MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepads",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern nint Pads(out int count);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetJoystickNameForID",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern nint Name(uint id);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepadVendorForID",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern ushort Vendor(uint id);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepadProductForID",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern ushort Product(uint id);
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
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepadAxis",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern short Axis(nint pad,int axis);
        [DllImport("SDL3.dll",EntryPoint="SDL_GetGamepadButton",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        internal static extern byte Button(nint pad,int button);
    }
}
