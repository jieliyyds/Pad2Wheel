// Offline prototype only. This file is linked into the internal test project,
// never into Pad2Wheel.exe. There is no device I/O, no HID request generation,
// no player route, no vJoy, and no official LX/ACC-percent fallback.
using System.Diagnostics;
using G7Probe;
using G7Pro.Extensions;

namespace G7Pro;

internal readonly record struct Kp40RawSix(short Gx, short Gy, short Gz, short Ax, short Ay, short Az, byte Mode)
{
    private static readonly byte[] Nibble = [0,10,6,15,1,12,2,9,14,3,7,13,4,11,5,8];
    private static byte Dec(byte value) => (byte)((Array.IndexOf(Nibble,(byte)(value >> 4)) << 4) | ((value & 15) ^ 8));
    // Exact response decoder from V8 94899ad: 64 bytes, report ID 2,
    // encoded command 0x35, six LE signed words, mode 1..4, no all-zero/echo.
    internal static bool TryDecode(ReadOnlySpan<byte> report, out Kp40RawSix raw)
    {
        raw=default;
        if(report.Length!=64 || report[0]!=2 || Dec(report[1])!=0x35)return false;
        short[] fields=new short[6];
        for(int i=0;i<6;i++)fields[i]=unchecked((short)(Dec(report[2+i*2]) | Dec(report[3+i*2])<<8));
        byte mode=Dec(report[14]);
        if(mode is <1 or >4 || fields.All(v=>v==0))return false;
        raw=new(fields[0],fields[1],fields[2],fields[3],fields[4],fields[5],mode);
        return true;
    }
    internal Vec Gyro=>new(Gx,Gy,Gz);
    internal Vec Accel=>new(Ax,Ay,Az);
    internal bool NotSaturated => Gx is > -30000 and < 30000 && Gy is > -30000 and < 30000 && Gz is > -30000 and < 30000 &&
        Ax is > short.MinValue and < short.MaxValue && Ay is > short.MinValue and < short.MaxValue && Az is > short.MinValue and < short.MaxValue;
}

// Only an explicitly labelled synthetic reference may instantiate this type.
// Actual 0x35 reply has NO independently trusted sample counter/timestamp and
// unknown postprocessed gyro gain, scale, axis mapping. Hardware cannot open.
internal sealed class Kp40SyntheticQualification
{
    internal MotionAxisMap Axes {get;}
    internal double GyroScale {get;}
    internal double AccelScale {get;}
    internal Vec GyroBias {get;}
    internal Vec AccelBias {get;}
    internal byte Mode {get;}
    private Kp40SyntheticQualification(MotionAxisMap axes,double gyroScale,double accelScale,Vec gyroBias,Vec accelBias,byte mode)
    {Axes=axes;GyroScale=gyroScale;AccelScale=accelScale;GyroBias=gyroBias;AccelBias=accelBias;Mode=mode;}
    internal static Kp40SyntheticQualification CreateKnownFixture(MotionAxisMap axes,double gyroScale,double accelScale,Vec gyroBias,Vec accelBias,byte mode)
    {
        // Scale values are supplied by the independent synthetic generator,
        // never estimated from LX, a short arc of ACC, or historic summaries.
        if(!axes.Valid || !double.IsFinite(gyroScale)||gyroScale<=0 ||
           !double.IsFinite(accelScale)||accelScale<=0 ||
           !(gyroBias.Length<=30000) || !(accelBias.Length<=30000) || mode is <1 or >4)
            throw new ArgumentException("Synthetic qualification lacks known scale/axis/mode.");
        return new(axes,gyroScale,accelScale,gyroBias,accelBias,mode);
    }
}

// The fixture clock and counter are independent of response arrival and
// intentionally *not* fabricated by the physical decoder. On real KP40 0x35
// these fields are absent: a host request ordinal cannot stand in for them.
internal readonly record struct Kp40OfflineCapture(byte[] Report,long SampleAt,long ReceivedAt,long SensorSequence,long Epoch);

internal sealed class Kp40NativeEvidenceFeed : IPhysicalMotionFeed
{
    private readonly Kp40SyntheticQualification qualification;
    private readonly Func<long> now;
    private readonly List<PhysicalMotionSample> pending=[];
    private bool opened,disposed,faulted;
    private long lastAt,lastReceive,lastSeq,epoch,repeatedFrom;
    private Kp40RawSix? lastRaw;
    public string Name=>"KP40 synthetic physical evidence only";
    internal const double Gap=Steering.MaximumGap, Stale=Steering.Timeout;
    internal Kp40NativeEvidenceFeed(Kp40SyntheticQualification proof,Func<long> clock)
    {qualification=proof??throw new ArgumentNullException(nameof(proof));now=clock??throw new ArgumentNullException(nameof(clock));}
    // No real hardware route exists until genuinely independent qualification
    // and a trustworthy sample-clock mechanism are demonstrated.
    internal static bool HardwareQualified => false;
    internal static IPhysicalMotionFeed OpenHardware() => throw new NotSupportedException("0x35 hardware is unqualified; native physical mode is disabled.");
    public void Open(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(opened||disposed||faulted)throw new InvalidOperationException("Offline feed cannot reopen.");
        opened=true;
    }
    private bool Fault(){faulted=true;pending.Clear();return false;}
    internal bool Observe(Kp40OfflineCapture sample)
    {
        if(!opened||disposed||faulted)return false;
        long tick=now();
        if(sample.Report==null || !Kp40RawSix.TryDecode(sample.Report,out var raw) || !raw.NotSaturated ||
           raw.Mode!=qualification.Mode || sample.Epoch<=0 || sample.SensorSequence<=0 || sample.SampleAt<=0 ||
           sample.ReceivedAt<sample.SampleAt || sample.ReceivedAt>tick ||
           Frame.Seconds(sample.ReceivedAt,sample.SampleAt)>Gap || Frame.Seconds(tick,sample.SampleAt)>=Stale ||
           (lastAt!=0 && (sample.Epoch!=epoch || sample.SensorSequence!=lastSeq+1 ||
             sample.SampleAt<=lastAt || sample.ReceivedAt<=lastReceive ||
             Frame.Seconds(sample.SampleAt,lastAt)>Gap || Frame.Seconds(sample.ReceivedAt,lastReceive)>Gap)))
            return Fault();
        // Identical six fields under purportedly new metadata for 250 ms may
        // be a frozen cache. Valid quantized stillness may also be rejected:
        // fail closed rather than advertise indistinguishable sensor data.
        if(lastRaw==raw){if(Frame.Seconds(sample.SampleAt,repeatedFrom)>=Stale)return Fault();}
        else repeatedFrom=sample.SampleAt;
        Vec gyr=qualification.Axes.Apply(raw.Gyro-qualification.GyroBias)*qualification.GyroScale;
        Vec acc=qualification.Axes.Apply(raw.Accel-qualification.AccelBias)*qualification.AccelScale;
        var physical=new PhysicalMotionSample(sample.SampleAt,sample.SensorSequence,sample.Epoch,SourceHealth.Ready,gyr,acc);
        if(!PhysicalMotionAdapter.TryFrame(physical,MotionAxisMap.Identity,tick,out _)||pending.Count>=PhysicalMotionAdapter.MaxDrain)
            return Fault();
        pending.Add(physical);
        lastAt=sample.SampleAt;lastReceive=sample.ReceivedAt;lastSeq=sample.SensorSequence;epoch=sample.Epoch;lastRaw=raw;
        return true;
    }
    public void Heartbeat(long tick){if(lastAt!=0&&(tick<lastAt||Frame.Seconds(tick,lastAt)>=Stale))Fault();}
    public void Check()
    {
        Heartbeat(now());
        if(disposed||faulted||!opened)throw new UserIssue("Unqualified, stale, or invalid native motion.");
    }
    public bool Drain(Action<PhysicalMotionSample> consume)
    {
        Heartbeat(now());
        if(!opened||disposed||faulted)return false;
        foreach(var s in pending)if(Frame.Seconds(now(),s.At)>=Stale)return Fault();
        foreach(var s in pending)consume(s);
        pending.Clear();return true;
    }
    public void Dispose(){disposed=true;pending.Clear();}
}
