using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    // Intended only for an isolated Windows runner WITHOUT a physical receiver.
    // The UI dispatcher is the process main thread and the engine/game output is never started.
    internal static int VerifyDirewolf(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = Path.Combine(folder, "direwolf4-smoke.txt");
        var lines = new List<string>();
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            lines.Add("PASS " + name);
        }
        try
        {
            var preset = DeviceMap.DirewolfPreset;
            Check(preset.CanStart && !preset.UsesPad && preset.Valid, "Flydigi input does not require G7/XInput");
            var mixed = RoutingDraft.Preset(DeviceMap.Default, Source.Direwolf4, true);
            Check(mixed.Valid && mixed.Pedals == Source.Direwolf4 && mixed.Buttons == Source.Direwolf4, "Preset uses one SDL handle");
            var setup = preset.Bind(null);
            var (motion, mixer) = Channels.Create(setup, true);
            using (motion)
            {
                Check(motion is FlydigiDirewolf4MotionSource f && ReferenceEquals(f.Triggers,mixer.Pedals) && ReferenceEquals(f.Keys,mixer.Buttons), "Motion, triggers and keys share the selected receiver");
                mixer.Pedals.Open(); mixer.Buttons.Open();
                Check(!mixer.Read(1, out var pad,out var ambiguous) && !ambiguous && pad.Buttons==0 && pad.Throttle==0 && pad.Brake==0 && mixer.GripSlot==-1, "Disconnected receiver never drives axes/buttons or another controller's rumble");
                var native=NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,"SDL3.dll"));
                try
                {
                    var exports=typeof(FlydigiDirewolf4MotionSource).GetNestedType("S",BindingFlags.NonPublic)
                        .GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)
                        .Select(x=>x.GetCustomAttribute<DllImportAttribute>()).OfType<DllImportAttribute>().ToArray();
                    Check(exports.Length>=15 && exports.All(x=>NativeLibrary.TryGetExport(native,x.EntryPoint,out _)), "Every SDL native entry point exists in the packaged DLL");
                }
                finally { NativeLibrary.Free(native); }
                try { motion.Open(CancellationToken.None); throw new InvalidOperationException("Hardware-free runner unexpectedly opened a receiver."); }
                catch(UserIssue e) { Check(e.Message.Contains("未识别到冰原狼 4"),"Real SDL starts and fails closed when no receiver is present"); }
            }
            FlydigiDirewolf4MotionSource.VerifySynthetic();
            Check(true, "Synthetic sensor pair, input units, calibration and turn direction");
            var ph = preset.Add(Source.Phone).Assign(Role.Dashboard,Source.Phone).Assign(Role.Steering,Source.Phone);
            Check(ph.Valid && ph.Dashboard==Source.Phone && ph.Pedals==Source.None && ph.Buttons==Source.None, "Changing away from Flydigi drops only channels depending on its handle");
            Check(!((ph with {Pedals=Source.Direwolf4}).Valid), "Flydigi buttons/triggers cannot bind to an unopened receiver");
            Check(DeviceMap.Default.Bind(null)==ChannelSetup.Default, "Unchanged G7 profile still uses its original source");
            var phone = new PhoneInput();
            var (phoneMotion,_) = Channels.Create(ph.Bind(phone),true);
            Check(ReferenceEquals(phoneMotion,phone), "Phone steering still uses phone calibration path");
            var outputs = LogicalOutput.Table(preset);
            Check(outputs.Length==17 && outputs.All(o=>o.Assigned && o.Origin.Contains("冰原狼")), "vJoy logical X/Y/Z and fourteen buttons all use the selected receiver");
            var p = new Profiles(Path.Combine(folder,"direwolf-ephemeral-"+Guid.NewGuid().ToString("N")),preset);
            Check(p.Devices==preset && p.NeedsSetupGuide() && !Diagnostics.Root.EndsWith(@"G7ProWheel\V1",StringComparison.OrdinalIgnoreCase), "Cold start selects Flydigi in an isolated profile and keeps guide");
            p.SaveDevices(ph); Check(new Profiles(p.Root,preset).Devices==ph,"Explicit saved selection survives relaunch");
            p.SaveDevices(preset);
            var w = new MainWindow(p,forVerification:true);
            var main = w.VerifyPage("home",new Telemetry("待启动"));
            static IEnumerable<DependencyObject> Tree(DependencyObject parent)
            {
                yield return parent;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                    foreach(var descendant in Tree(VisualTreeHelper.GetChild(parent,i))) yield return descendant;
            }
            Check(Tree(main).OfType<Button>().Any(b=>Equals(b.Content,"60° 手持快速校准")),"Receiver home exposes real 60-degree calibration action");
            w.Close();
            TestMotion(lines); TestChannels(lines); TestShutdown(lines);
            File.WriteAllLines(log,lines.Prepend("PASS - hardware-free Windows acceptance, physical direction/range/device output NOT tested"));
            return 0;
        }
        catch(Exception e) { File.WriteAllLines(log, lines.Append(e.ToString()).Prepend("FAIL")); return 1; }
    }
}
