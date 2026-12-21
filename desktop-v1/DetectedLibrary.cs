using System.Windows;
using System.Windows.Controls;
using G7Pro.Extensions;
namespace G7Pro;
internal sealed partial class MainWindow
{
    // Inventory only. No serial streams, no endpoint binding, no auto-assignment.
    // Pipe names are not proof of presence. Only list pre-registered serial
    // addresses or game-class HID descriptors actually readable now.
    private static (string Name,string Desc)[] ReadHomeExternalInventory(DeviceMap saved)
    {
        var rows=new List<(string,string)>();
        try
        {
            var hids=GenericHIDProvider.Discover().Take(12).ToArray();
            int index=0;
            foreach(var (p,label) in hids)
            {
                var known=saved.Hardware.Ports.Any(x=>x.Type==p.Type && x.Address==p.Address);
                rows.Add((DeviceDisplayName.Hid(label,++index,RepeatedLabel(hids,label)),known?
                    "游戏 HID · 已登记，分配以保存的方案为准。":"游戏 HID · 可在设备与通道添加。"));
            }
        } catch(Exception e) when(e is System.IO.IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){}
        try
        {
            var serial=saved.Hardware.Ports.Where(p=>p.Type=="com").ToArray();
            if(serial.Length>0)
            {
                var live=WindowsPorts.Com().ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach(var p in serial.Where(p=>live.Contains(p.Address)))
                    rows.Add(("已登记串口 · "+p.Address,"端口存在；设备能力仍须在底座核对。"));
            }
        } catch(Exception e) when(e is System.IO.IOException or System.Security.SecurityException or UnauthorizedAccessException){}
        return rows.ToArray();
    }
    private static bool RepeatedLabel((Port Port,string Label)[] devices,string label) =>
        label!=null && devices.Count(h=>string.Equals(h.Label,label,StringComparison.OrdinalIgnoreCase))>1;
    private void OpenDetectedLibrary()
    {
        var dialog=Dialog("添加设备",620,502);
        var body=(Canvas)dialog.Content;
        Add(body,Text("已发现的输入",18,strong:true),24,69,457,32);
        var rows=new StackPanel();Add(body,Scroller(rows),24,108,567,247);
        var note=Text("扫描当前可用的手柄与游戏 HID。不会打开输出或读取串口数据。",14,colors.Muted);
        Add(body,note,24,360,565,42);
        var advanced=Action("手动登记外设　 USB 串口 / HID / 本机桥接　›",()=>{dialog.Close();PortsPanel();});
        Add(body,advanced,24,435,569,45); Identify(advanced,"device-add-manual");
        var cancel=new CancellationTokenSource();bool closed=false; Button refresh=null;
        refresh=Action("刷新",()=>Load());Add(body,refresh,496,64,96,32);
        void Row(string name,Action action,string id)
        {
            var b=Action(name,action);b.HorizontalContentAlignment=HorizontalAlignment.Left;
            b.MinHeight=45;b.Margin=new Thickness(0,0,4,5); Identify(b,id);rows.Children.Add(b);
        }
        async void Load()
        {
            if(closed)return;
            refresh.IsEnabled=false;rows.Children.Clear();rows.Children.Add(Text("正在读取设备…",14,colors.Muted));
            try
            {
                var (scan,hids)=await Task.Run(()=>
                {
                    var s=HomeInputScan.Read(cancel.Token);
                    var h=GenericHIDProvider.Discover().Take(24).ToArray();
                    return(s,h);
                },cancel.Token);
                if(closed)return;
                rows.Children.Clear();
                void SourceRow(Source src,string title,string padClass=null)
                {
                    Row(title+(Work.Has(src)?"　·　编辑用途":"　·　添加"),()=>{dialog.Close();EditDevice(src,padClass);},"device-add-"+src);
                }
                var detected=scan.DetectedRows(false,false);
                if(scan.G7()!=null) SourceRow(Source.G7,"盖世小鸡 G7 Pro　·　手柄体感");
                else foreach(var (item,_) in detected.Where(x=>x.Row.Kind==HomeInputKind.G7))
                    rows.Children.Add(Text(item.Title+"　·　"+item.Status,14,colors.Muted));
                if(scan.G7PhonePad()!=null) SourceRow(Source.Pad,"G7 Pro　·　油刹和按键","g7");
                else if(scan.Xbox() is { } xbox) SourceRow(Source.Pad,DeviceDisplayName.XInput(xbox.Slot)+"　·　油刹和按键","xbox");
                foreach(var (item,_) in detected.Where(x=>x.Row.Kind==HomeInputKind.Xbox && x.Row.Ticket==null))
                    rows.Children.Add(Text(item.Title+"　·　"+item.Status,14,colors.Muted));
                if(phoneHost?.Connected==true) SourceRow(Source.Phone,"手机　·　已连接");
                int index=0;
                foreach(var h in hids)
                {
                    var label=DeviceDisplayName.Hid(h.Label,++index,RepeatedLabel(hids,h.Label));
                    bool known=Work.Hardware.Ports.Any(p=>p.Type==h.Port.Type&&p.Address.Equals(h.Port.Address,StringComparison.OrdinalIgnoreCase));
                    if(known){rows.Children.Add(Text(label+"　·　已登记",14,colors.Muted));continue;}
                    Row(label+"　·　登记到草稿",()=>
                    {
                        if(Work.Hardware.Ports.Length>=8){note.Text="最多登记 8 个外设。";return;}
                        var next=Work.Register([..Work.Hardware.Ports,h.Port]);
                        if(!next.Valid){note.Text="设备地址或身份重复，未登记。";return;}
                        dialog.Close();Stage(next);
                    },"device-add-hid-"+index);
                }
                if(rows.Children.Count==0)rows.Children.Add(Text("尚未发现可用的手柄或游戏 HID。",15,colors.Muted));
                if(phoneHost?.Connected!=true)Row("添加手机来源　·　启用时扫码",()=>{dialog.Close();EditDevice(Source.Phone);},"device-add-phone-offline");
            }
            catch(OperationCanceledException){}
            catch{if(!closed){rows.Children.Clear();rows.Children.Add(Text("读取未完成，可刷新或手动登记外设。",15,colors.Muted));}}
            finally{if(!closed)refresh.IsEnabled=true;}
        }
        dialog.Loaded+=(_,_)=>Load();
        dialog.Closed+=(_,_)=>{closed=true;cancel.Cancel();};
        ShowOwnedDimmed(dialog);
        cancel.Dispose();
    }
}
