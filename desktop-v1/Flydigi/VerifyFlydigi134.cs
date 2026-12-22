using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    internal static int VerifyFlydigi134(string folder)
    {
        Directory.CreateDirectory(folder);
        string result=Path.Combine(folder,"flydigi-134.txt");
        var lines=new List<string>();
        void Ensure(bool condition,string name)
        {
            if(!condition) throw new InvalidOperationException(name);
            lines.Add("PASS "+name);
        }
        try
        {
            FlydigiMotionSource.VerifySynthetic();
            lines.Add("PASS model, HID/transport identities, no generic XInput, optional mapping, paired packets, steering and bounded retry");
            var (source,mixer)=Channels.Create(ChannelSetup.FlydigiLab,true);
            using(source)
            {
                Ensure(source is FlydigiMotionSource f && ReferenceEquals(f.Triggers,mixer.Pedals) &&
                    ReferenceEquals(f.Keys,mixer.Buttons) && mixer.GripSlot==-1,"production independently sourced buttons + pedals share exact motion receiver");
                Ensure(!mixer.Read(1,out var pad,out var multiple) && !multiple && pad.Throttle==0 &&
                    pad.Brake==0 && pad.Buttons==0,"no device cannot drive mapped outputs");
                var h=NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,"SDL3.dll"));
                try
                {
                    var dll=typeof(FlydigiMotionSource).GetNestedType("S",BindingFlags.NonPublic);
                    Ensure(dll.GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)
                        .Select(x=>x.GetCustomAttribute<DllImportAttribute>()).OfType<DllImportAttribute>()
                        .All(x=>NativeLibrary.TryGetExport(h,x.EntryPoint,out _)),"official pinned SDL exports the used functions");
                }
                finally { NativeLibrary.Free(h); }
                try { source.Open(CancellationToken.None); throw new InvalidOperationException("Runner must not have a physical Flydigi."); }
                catch(UserIssue error) { Ensure(error.Message.StartsWith("未识别到受支持的飞智",StringComparison.Ordinal),
                    "actual native ABI, init + one retry, fail closed with no receiver"); }
            }
            bool rejected=false;
            try { Channels.Create(ChannelSetup.FlydigiLab with { Pedals=ChannelSetup.XInputTriggers },true); }
            catch(UserIssue) { rejected=true; }
            Ensure(rejected,"cannot stitch an unrelated XInput trigger into the Flydigi path");
            using (var g7=Channels.Create(ChannelSetup.Default,true).Motion)
                Ensure(g7 is G7ProMotionSource,"normal G7 path stays independently selected");
            using(var phone=new PhoneInput())
                Ensure(ReferenceEquals(phone,Channels.Create(new(ChannelSetup.PhoneMotion,Phone:phone),true).Motion),
                    "phone route stays independent");
            File.WriteAllLines(result,lines.Prepend("PASS (Windows no-hardware acceptance only)"));
            return 0;
        }
        catch(Exception e) { File.WriteAllLines(result,lines.Append(e.ToString()).Prepend("FAIL")); return 1; }
    }
}
