using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Kp40Mapped;
namespace G7Pro;

internal static partial class Verification
{
    internal static int VerifyKp40MappedUi(string folder)
    {
        Directory.CreateDirectory(folder);string result=Path.Combine(folder,"retired-input-guard.txt");
        string temp=Path.Combine(folder,"retired-input-"+Guid.NewGuid().ToString("N"));
        try
        {
            Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var initial=new Profiles(temp);initial.SaveDevices(DeviceMap.Default);
            string path=Path.Combine(temp,"devices.json");
            File.WriteAllText(path,JsonSerializer.Serialize(DeviceMap.Kp40Trial));
            byte[] original=File.ReadAllBytes(path);
            var store=new Profiles(temp);
            Require(store.InvalidDevices&&store.Devices==DeviceMap.Empty&&!store.Devices.CanStart,
                "legacy mapped config is blocked, not silently converted");
            var id=new Identity(new string('A',64),new string('B',64),0,BindingProof.UniqueTopologyInference);
            var scan=new HomeInputScan([],[0],true,null,false,MappedProof:id);
            static IEnumerable<DependencyObject> Walk(DependencyObject node)
            {
                yield return node;foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                    foreach(var entry in Walk(child))yield return entry;
            }
            var win=new MainWindow(store,true);
            Exception failure=null;bool checkedUi=false;HomeInputTicket selection=null;int ticks=0;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
            timer.Tick+=(_,_)=>{
                var chooser=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="连接设备");
                if(chooser==null)return;
                try
                {
                    if(++ticks>250)throw new TimeoutException("chooser");
                    var buttons=Walk(chooser).OfType<Button>().ToArray();
                    Button Find(string name)=>buttons.SingleOrDefault(x=>AutomationProperties.GetAutomationId(x)==name);
                    if(Find("home-connect-refresh")?.IsEnabled!=true)return;
                    Require(Find("home-connect-kp40-experiment")==null,"retired plan absent from actual shipped picker");
                    Require(Find("home-connect-phone-full")?.IsEnabled==true,"phone full control available");
                    Require(Find("home-connect-start")?.IsEnabled==false,"no automatic alternate route");
                    checkedUi=true;timer.Stop();chooser.Close();
                }
                catch(Exception ex){failure=ex;timer.Stop();chooser.Close();}
            };
            try
            {
                win.VerifyPage("home",new Telemetry("未启动"));timer.Start();
                win.VerifyHomeConnections(_=>scan,t=>selection=t,useRuntimeMap:true);
                Require(checkedUi&&failure==null&&selection==null,failure?.Message??"no selection");
                Require(File.ReadAllBytes(path).SequenceEqual(original),"opening picker preserves old config bytes");
            }
            finally{timer.Stop();win.Close();}
            var check=new List<string>();TestKp40MappedCore(check);
            File.WriteAllText(result,"PASS: shipped chooser has no retired route; stale settings remain untouched; forced engine route rejected before IO. No physical controller test.");
            return 0;
        }
        catch(Exception e){File.WriteAllText(result,"FAIL: "+e);return 1;}
        finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
    }
}
