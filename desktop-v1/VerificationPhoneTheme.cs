using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace G7Pro;

internal sealed partial class MainWindow
{
    internal void VerifyAttachThemeHost(PhoneHost host)
    {
        if (!verifying) throw new InvalidOperationException("Only the isolated UI fixture may attach a loopback host.");
        phoneHost = host;
        Rebuild();
    }
}

internal static partial class Verification
{
    // Real settings controls, persisted selection and production WSS serializer.
    // The isolated loopback host is dashboard-only; no physical inputs, driver or game.
    private static void TestPhoneTheme(string root,string folder)
    {
        var store = new Profiles(Path.Combine(root,"phone-theme-fixture"));
        store.SaveDevices(DeviceMap.Default);
        var win = new MainWindow(store,true);
        var stopped = new Telemetry("主题联动验收");
        var experiment = new PhoneHost(new("policy-fixture",IPAddress.Loopback,8),true,()=>stopped,_=>{},
            dashboard:true,raceHub:new RaceHub(0),touchPedals:true,touchButtons:true,handheld:true,experimentalPhoneHaptics:true);
        // This path is executed in the extracted shipping application, not
        // the PhoneTests assembly. Even an explicit experimental argument
        // cannot enable phone vibration inside production builds.
        try { Require(!experiment.PhoneHapticsEnabled,"shipping phone vibration hard-disabled, even with explicit experimental argument"); }
        finally { experiment.StopAsync().GetAwaiter().GetResult(); }
        var host = new PhoneHost(new("theme-fixture",IPAddress.Loopback,8),false,()=>stopped,_=>{},dashboard:true);
        using var peer = new ClientWebSocket();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        peer.Options.Proxy=null;
        peer.Options.SetRequestHeader("Origin",host.Origin);
        peer.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==host.Fingerprint;
        string authTheme=null, statusTheme=null;
        int statuses=0;
        var report=new List<string>();
        Task receiver=null;
        try
        {
            win.VerifyPage("settings",stopped);
            win.VerifyAttachThemeHost(host);
            Require(host.Theme=="apex-dark","new host follows actual default desktop palette");
            Task.Run(host.StartAsync).GetAwaiter().GetResult();
            receiver=Task.Run(async()=>
            {
                var ct=deadline.Token;
                await peer.ConnectAsync(new Uri(host.Origin.Replace("https:","wss:")+"/wheel"),ct);
                async Task Send(string message)=>await peer.SendAsync(Encoding.UTF8.GetBytes(message),WebSocketMessageType.Text,true,ct);
                async Task<JsonElement> Read()
                {
                    using var message=new MemoryStream();
                    var bytes=new byte[4096];
                    while(true)
                    {
                        var packet=await peer.ReceiveAsync(bytes.AsMemory(),ct);
                        if(packet.MessageType!=WebSocketMessageType.Text)throw new InvalidOperationException("theme fixture lost WSS");
                        message.Write(bytes,0,packet.Count);
                        if(packet.EndOfMessage)break;
                    }
                    using var json=JsonDocument.Parse(message.ToArray());return json.RootElement.Clone();
                }
                await Send(host.Link.Split('#')[1]);
                Volatile.Write(ref authTheme,(await Read()).GetProperty("theme").GetString());
                while(!ct.IsCancellationRequested)
                {
                    var info=await Read();
                    Volatile.Write(ref statusTheme,info.GetProperty("theme").GetString());
                    Interlocked.Increment(ref statuses);
                    await Send("["+info.GetProperty("echo").GetInt64()+",0]");
                }
            });
            void AwaitTheme(string value)
            {
                Require(SpinWait.SpinUntil(()=>receiver.IsCompleted||Volatile.Read(ref statusTheme)==value,4000),"same WSS must deliver "+value);
                if(receiver.IsCompleted)receiver.GetAwaiter().GetResult();
                Require(host.Connected&&peer.State==WebSocketState.Open&&Volatile.Read(ref statusTheme)==value,
                    "theme updates do not disconnect or restart socket");
            }
            AwaitTheme("apex-dark");
            Require(Volatile.Read(ref authTheme)=="apex-dark","auth includes the current visual palette");
            string[] schemes=["mono-dark","classic-dark","apex-light","mono-light","classic-light","apex-dark"];
            foreach(string key in schemes)
            {
                var button=DraftButton((DependencyObject)win.Content,"theme-"+key);
                Require(button.IsEnabled,"real settings selector available");
                int before=Volatile.Read(ref statuses);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(PitPalette.Resolve(store.Settings).Key==key&&host.Theme==key,"actual WPF theme control publishes saved appearance");
                AwaitTheme(key);
                Require(Volatile.Read(ref statuses)>before,"new theme arrives on existing status stream");
                report.Add(key+" → real WPF button → persisted theme → same authenticated WSS status");
            }
            host.SetTheme("https://example.invalid/color");
            Require(host.Theme=="apex-dark","arbitrary theme rejected without changing the current palette");
            Require(host.Input.Diagnostic==null,"theme selection does not synthesize motion");
            File.WriteAllText(Path.Combine(folder,"phone-theme-wpf.txt"),"PASS: shipping phone vibration hard-disabled even with explicit experimental argument; six real WPF palette selections on one authenticated loopback WSS connection; input untouched.\n"+string.Join("\n",report));
        }
        finally
        {
            deadline.Cancel();peer.Abort();
            if(receiver!=null)try { receiver.GetAwaiter().GetResult(); } catch { }
            try { Task.Run(host.StopAsync).GetAwaiter().GetResult(); }
            finally { win.VerifyAttachThemeHost(null);win.Close(); }
        }
    }
}
