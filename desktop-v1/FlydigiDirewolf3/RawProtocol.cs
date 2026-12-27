#nullable enable
using System;

namespace G7Pro.FlydigiDirewolf3;

// DIAGNOSTIC CORE ONLY. No Windows/HID/SDL/vJoy driver, no command generation,
// no app route. This attests already observed metadata and strictly decodes
// raw counts; it MUST NOT construct PhysicalMotionSample or infer SI axes.
internal readonly record struct UsbEvidence(
    ushort Vendor, ushort Product, ushort Revision, byte Interface,
    ushort UsagePage, ushort Usage, ushort InputBytes, ushort OutputBytes,
    byte InputId, byte OutputId, bool SameUsbRoot, bool UniqueNativeEndpoint,
    bool DInputReceiverConfirmed, bool ReceiverMarkerConfirmed);

internal readonly record struct NativeIdentity(byte Type, ushort Firmware, byte Link);

internal readonly record struct RawCounts(short Gx, short Gy, short Gz,
    short Ax, short Ay, short Az, byte LT, byte RT)
{
    internal bool HasAnyMotionField => Gx!=0 || Gy!=0 || Gz!=0 || Ax!=0 || Ay!=0 || Az!=0;
}

internal static class RawProtocol
{
    internal const int ReportBytes = 32;
    internal const byte DeviceType = 95;
    internal const ushort Firmware = 0x5315;
    internal const byte WirelessLink = 0;

    internal static bool IsExactReceiver(UsbEvidence e) =>
        e.Vendor==0x04B4 && e.Product==0x2412 && e.Revision==0x0100 &&
        e.Interface==2 && e.UsagePage==0xFFA0 && e.Usage==1 &&
        e.InputBytes==ReportBytes && e.OutputBytes==ReportBytes &&
        e.InputId==4 && e.OutputId==5 && e.SameUsbRoot &&
        e.UniqueNativeEndpoint && e.DInputReceiverConfirmed && e.ReceiverMarkerConfirmed;

    // 04 FF alone is insufficient: the documented read-only identity reply
    // marker is EC at byte 15. Never interpret a state frame as identity.
    internal static bool TryIdentity(ReadOnlySpan<byte> b, out NativeIdentity identity)
    {
        identity=default;
        if (b.Length!=ReportBytes || b[0]!=4 || b[1]!=0xFF || b[15]!=0xEC)
            return false;
        var found=new NativeIdentity(b[3], (ushort)(b[9] | (b[10]<<8)), b[13]);
        if(found.Type!=DeviceType || found.Firmware!=Firmware || found.Link!=WirelessLink)
            return false;
        identity=found;
        return true;
    }

    internal static bool Matches(UsbEvidence metadata, NativeIdentity identity) =>
        IsExactReceiver(metadata) && identity==new NativeIdentity(DeviceType,Firmware,WirelessLink);

    // These byte pairs reflect SDL preview-3.5.2 V1 layout. Gyro yaw is
    // split: 18/20, NOT 18/19; raw accel counts are deliberately NOT signed
    // into a physical frame or converted with SDL nominal scale.
    private static short I16(byte lo,byte hi)=>unchecked((short)(lo | (hi<<8)));
    internal static bool TryState(ReadOnlySpan<byte> b, out RawCounts counts)
    {
        counts=default;
        if (b.Length!=ReportBytes || b[0]!=4 || b[1]!=0xFE)
            return false;
        var sample=new RawCounts(
            I16(b[26],b[27]), I16(b[18],b[20]), I16(b[29],b[30]),
            I16(b[11],b[12]), I16(b[15],b[16]), I16(b[13],b[14]),
            b[23],b[24]);
        // A pure gyro-zero stationary frame is valid when gravity is present.
        // All-zero six-axis payload is NOT usable native-motion evidence.
        if(!sample.HasAnyMotionField)return false;
        counts=sample;
        return true;
    }
}

// Only tracks the integrity of a passive diagnostic stream. The caller is
// responsible for attesting native endpoint and capturing a monotonic HOST
// acquisition timestamp; this type is not evidence of a real HID connection.
// No re-opening/retrying/reacquiring on fault. No driving output at any state.
internal sealed class DiagnosticSequence
{
    internal const long TimeoutMicroseconds=250_000;
    private long epoch,lastSequence,lastUs;
    private bool bound,faulted;
    internal bool Faulted=>faulted;
    internal bool TryBind(UsbEvidence metadata, ReadOnlySpan<byte> identityReport, long newEpoch)
    {
        if(bound || faulted || newEpoch<=0 ||
            !RawProtocol.TryIdentity(identityReport,out var identity) ||
            !RawProtocol.Matches(metadata,identity))return Fault();
        epoch=newEpoch;
        bound=true;
        return true;
    }
    internal bool Push(ReadOnlySpan<byte> report,long sourceEpoch,long sequence,long atUs,long nowUs,
        out RawCounts sample)
    {
        sample=default;
        if(!bound||faulted||sourceEpoch!=epoch||sequence<=0||atUs<=0||nowUs<atUs||
            nowUs-atUs>=TimeoutMicroseconds||
            (lastSequence!=0&&(lastSequence==long.MaxValue||sequence!=lastSequence+1||
            atUs<=lastUs||atUs-lastUs>=TimeoutMicroseconds))||
            !RawProtocol.TryState(report,out var decoded))return Fault();
        lastSequence=sequence;
        lastUs=atUs;
        sample=decoded;
        return true;
    }
    internal bool IsFresh(long nowUs)
    {
        if(!bound||faulted||lastSequence==0)return false;
        return nowUs>=lastUs&&nowUs-lastUs<TimeoutMicroseconds || Fault();
    }
    private bool Fault(){faulted=true;return false;}
}
