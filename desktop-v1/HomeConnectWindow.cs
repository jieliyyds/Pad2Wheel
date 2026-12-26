using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using G7Probe;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private DeviceMap homeRunMap;
    private HomeInputTicket isolationTicket;
    private bool homeConnectOpen;
    private HomeInputTicket resumeAfterPhonePair;
    private Func<CancellationToken, HomeInputScan> homeScanFixture;
    private Action<HomeInputTicket> homeSelectedFixture;

    internal DeviceMap LastConnectionMapForTest {get; private set;}
    private bool? homePhoneSteeringFixture;
    internal void VerifyHomeConnections(Func<CancellationToken, HomeInputScan> probe, Action<HomeInputTicket> selected,
        bool? pairedPhone = null, HomeInputTicket resume = null, bool useRuntimeMap = false)
    {
        if (!verifying) throw new InvalidOperationException("Isolated home fixture only.");
        // Static screenshots inject sampleMap; an actual connection-route
        // fixture instead observes the real in-memory plan selected by the picker.
        var previewMap=sampleMap;
        if(useRuntimeMap)sampleMap=null;
        homeScanFixture = probe;
        homeSelectedFixture = selected;
        homePhoneSteeringFixture = pairedPhone;
        resumeAfterPhonePair = resume;
        try { homeStart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        finally
        {
            homeScanFixture = null;
            homeSelectedFixture = null;
            homePhoneSteeringFixture = null;
            resumeAfterPhonePair = null;
            if(useRuntimeMap)sampleMap=previewMap;
        }
    }


    private bool ReadPhoneSteering() =>
        homePhoneSteeringFixture ??
        (phoneHost is { Steering: true, Connected: true });
    private sealed record PendingConnect(ConnectPlan Plan, DeviceMap Layout, HomeInputTicket Ticket);
    private PendingConnect pairedPlan;
    private bool hasCustomLaunch;

    internal void OpenHomeConnections(bool afterAdmin = false, string receipt = null)
    {
        if (homeConnectOpen || engine.Busy || changingHost || clearing || isolationBusy) return;
        if (RoutingCleanupUnconfirmed) { Banner(CleanupUnconfirmedText); return; }
        if (draft?.Dirty == true)
        {
            Navigate("devices");
            Banner("草稿还没有保存。要使用这份分配，请点「保存并启用」。");
            return;
        }
        var saved = store.Devices;
        bool haveSaved = System.IO.File.Exists(System.IO.Path.Combine(store.Root,"devices.json")) || hasCustomLaunch;
        var pending = resumeAfterPhonePair != null && ReadPhoneSteering() ? pairedPlan : null;
        if (pending == null && resumeAfterPhonePair is { } testResume && homeScanFixture != null)
            pending = new(ConnectPlan.Saved,saved,testResume);
        pairedPlan = null;
        resumeAfterPhonePair = null;
        if (afterAdmin && receipt != null) pending = ParseG7Receipt(receipt,saved);
        var afterSave = hasCustomLaunch;
        hasCustomLaunch = false;
        bool mappedOpted=false,mappedReverse=false;
        HomeInputScan Probe(CancellationToken cancel)
        {
            if (verifying && homeScanFixture != null) return homeScanFixture(cancel);
            var result=HomeInputScan.Read(cancel,gameInput:!mappedOpted,describeIssue:e => InputReport.FaultText(InputReport.Classify(e,InputPhase.ChannelBinding)));
            if(!mappedOpted)return result;
            cancel.ThrowIfCancellationRequested();
            var observed=new Kp40Mapped.WindowsReadOnly().Read();
            return result with{MappedProof=observed.Sample?.Identity,MappedReverse=mappedReverse,MappedFailure=observed.Failure};
        }
        bool AdminNeeded()
        {
            if (verifying && homeSelectedFixture != null) return false;
            return !ServiceAccess.Admin;
        }
        // A successful, explicitly requested QR/UAC handoff is re-scanned
        // without asking for the same input again. If proof changes, do not
        // borrow any other slot: leave the picker open and wait for the user.
        bool auto = afterSave || pending != null;
        bool noImplicit = afterAdmin && pending == null;
        bool reselect = false, busy = false, dead = false, loading = true;
        ConnectPlan selected = pending?.Plan ?? (haveSaved ? ConnectPlan.Saved : ConnectPlan.Unselected);
        bool dash = pending?.Layout.Dashboard == Source.Phone || pending == null && saved.Dashboard == Source.Phone;
        HomeInputScan found = null;
        (string Name,string Desc)[] external=[];
        HomeInputTicket picked = null;
        PendingConnect accepted = null;
        bool custom = false, showReport = false;
        string message = noImplicit ? "当前分配已变化，请核对后开始。" : "";
        bool syncingDashboard = false;
        int generation = 0;
        CancellationTokenSource scan = null;
        var dialog = Dialog("连接设备", 842, 572);
        if (dialog.Owner == null && IsVisible) dialog.Owner = this;
        if (verifying && homeSelectedFixture != null) { dialog.ShowActivated = false; dialog.Opacity = 0; }
        var body = (Canvas)dialog.Content;
        Add(body,Text("电脑找到了什么？",19,strong:true),24,73,305,32);
        Add(body,Text("选择使用方案",19,strong:true),371,73,441,32);
        Add(body,new Border{ Background=colors.Edge },348,73,1,411);
        var inventory = new StackPanel();
        Add(body,Scroller(inventory),24,120,307,345);
        var choices = new StackPanel();
        Add(body,Scroller(choices),371,119,446,308);
        var display = new CheckBox { Content="手机显示仪表", Foreground=colors.Ink, FontSize=16, VerticalContentAlignment=VerticalAlignment.Center };
        Identify(display,"home-connect-dashboard");
        Add(body,display,377,437,424,34);
        var hint=Text("",14,colors.Muted); Add(body,hint,24,482,791,39);
        var back=Action("返回",dialog.Close);
        Button refresh=null,go=null;
        var report=Action("查看并导出诊断",()=>{showReport=true;dialog.Close();});
        Add(body,report,24,524,166,34);
        Identify(report,"home-connect-diagnostics");
        refresh=Action("重新检测",()=>Scan());
        go=Action("开始",()=>Confirm(),true);
        Add(body,back,519,524,80,34); Add(body,refresh,608,524,98,34); Add(body,go,716,524,100,34);
        Identify(go,"home-connect-start"); Identify(refresh,"home-connect-refresh"); Identify(back,"home-connect-back");

        DeviceMap Layout() => pending?.Layout ?? ConnectionPlan.Layout(selected,saved,dash);
        HomeInputTicket Offer(ConnectPlan id) => ConnectionPlan.Resolve(id,ConnectionPlan.Layout(id,saved,dash),found);
        void Select(ConnectPlan id)
        {
            if (busy) return;
            if(id==ConnectPlan.Kp40MappedExperiment)
            {
                if(phoneHost!=null){message="请先关闭手机配对，再选择临时北通实验。";Draw();return;}
                if(!ConfirmMappedExperiment(dialog,out mappedReverse))return;
                auto=false;pending=null;noImplicit=reselect=false;selected=id;dash=false;message="";picked=null;
                mappedOpted=true;Scan();return;
            }
            mappedOpted=false;
            if (id == ConnectPlan.Custom) { custom = true; dialog.Close(); return; }
            auto = false; pending = null; noImplicit = reselect = false; selected = id;
            if (id == ConnectPlan.Saved) dash = saved.Dashboard == Source.Phone;
            if (id == ConnectPlan.PhoneFull) dash = true;
            message = ""; picked = Offer(id); Draw();
        }
        void Entry(StackPanel list,string title,string desc,Action click,string automation,bool enabled,bool active=false)
        {
            var labels=new StackPanel();
            labels.Children.Add(Text(title,16,strong:true)); labels.Children.Add(Text(desc,13,colors.Muted));
            var button=Action("",click);
            button.Content=labels; button.HorizontalContentAlignment=HorizontalAlignment.Left;
            button.Padding=new Thickness(10,4,7,4); button.MinHeight=51; button.Margin=new Thickness(0,0,3,5);
            button.IsEnabled=!busy && enabled; button.BorderBrush=active?colors.Accent:colors.Edge;
            Identify(button,automation);
            System.Windows.Automation.AutomationProperties.SetName(button,title+" · "+desc); list.Children.Add(button);
        }
        void Draw()
        {
            if(dead)return;
            inventory.Children.Clear();choices.Children.Clear();
            var empty=found??new HomeInputScan([],[],false,null,false);
            bool paired=ReadPhoneSteering();
            var rows=empty.DetectedRows(paired,phoneHost is {Steering:false,Connected:true},phoneHost?.Connected==true);
            foreach(var (row,automationId) in rows)
            {
                // Separate a detected input from a verified routing ticket.
                var id=row.Kind switch {HomeInputKind.G7=>ConnectPlan.G7,HomeInputKind.Xbox=>ConnectPlan.PhoneXbox,_=>ConnectPlan.Phone};
                Entry(inventory,row.Title,row.Status,()=>
                {
                    if(row.Kind==HomeInputKind.G7EightK)
                    {
                        G7EightKProbe.Show(dialog, row.Ticket.Root); return;
                    }
                    if(row.Kind!=HomeInputKind.Xbox)
                    {
                        // An explicit single-device shortcut never adds a second
                        // dashboard/steering source from the previous saved plan.
                        dash=false;Select(id);return;
                    }
                    // “I see this Xbox” is never consent to connect a phone.
                    auto=false;pending=null;picked=null;noImplicit=true;reselect=false;
                    message="这路 XInput 可读取油刹和按键，不能用作体感转向。请选择右边的组合或自定义分配。";Draw();
                },automationId,row.Ticket!=null);
            }
            foreach(var (name,desc) in external)
                Entry(inventory,name,desc,()=>Select(ConnectPlan.Custom),"device-found-external-"+inventory.Children.Count,true);
            if(inventory.Children.Count==0)inventory.Children.Add(Text(loading?"正在读取设备…":"暂未发现已连接的输入设备。手机可在右边选好方案后扫码。",15,colors.Muted));
            if(haveSaved) AddPlan(ConnectPlan.Saved,ConnectionPlan.Detail(saved),"saved");
            AddPlan(ConnectPlan.PhoneFull,"无需手柄：手机手持 ±90°满舵，触屏油刹、换挡、手刹和暂停。","phone-full");
            if(empty.Receivers.Length>0) AddPlan(ConnectPlan.G7,"手柄体感转向，两侧扳机负责油门和刹车；需核对已支持的体感型号。","g7");
            if(empty.Receivers.Length>0) AddPlan(ConnectPlan.PhoneG7,"手机管转向，使用已核对的专用手柄输入；需核对接收器。","g7phonepad");
            AddPlan(ConnectPlan.PhoneXbox,"这路 XInput 只读取油刹和按键，不读取体感。","xbox");
            AddPlan(ConnectPlan.Phone,"只读取手机转向，不分配油刹。","phone");
            Entry(choices,(selected==ConnectPlan.Kp40MappedExperiment?"●  ":"")+ConnectionPlan.Title(ConnectPlan.Kp40MappedExperiment),
                "仅原装 2.4G 与已确认官方左摇杆映射；非原生六轴。需明确选择后核对。",()=>Select(ConnectPlan.Kp40MappedExperiment),
                "home-connect-kp40-experiment",!loading,selected==ConnectPlan.Kp40MappedExperiment);
            Entry(choices,ConnectionPlan.Title(ConnectPlan.Custom),"到「设备与通道」添加设备、分配用途。",()=>Select(ConnectPlan.Custom),"home-connect-custom",true);
            void AddPlan(ConnectPlan id,string note,string key)
            {
                bool available=found!=null && Offer(id)!=null;
                string suffix=!loading && !available?"　·　缺少所需输入":"";
                Entry(choices,(selected==id?"●  ":"")+ConnectionPlan.Title(id), note+suffix,
                    ()=>Select(id),"home-connect-"+key,!loading && (available || id==ConnectPlan.Saved),selected==id);
            }
            syncingDashboard = true;
            try { display.IsChecked=dash; }
            finally { syncingDashboard = false; }
            display.IsEnabled=!busy && selected is not (ConnectPlan.Saved or ConnectPlan.Unselected or ConnectPlan.Kp40MappedExperiment);
            display.ToolTip=selected==ConnectPlan.Saved?"沿用已保存的仪表设置；如需修改，请选自定义分配。":"本次把手机作为仪表；不修改保存的分配。";
            var map=Layout();
            bool needsQR=map.Steering==Source.Phone && !paired;
            go.Content=needsQR?"扫码配对":"开始";
            go.IsEnabled=!(busy||loading||noImplicit||reselect) && picked!=null;
            refresh.IsEnabled=!(loading||busy);
            report.IsEnabled=!busy && !loading;
            hint.Text=message!=""?message:loading?(afterSave?"正在核对已保存方案所需的设备…":"正在检测…"):selected==ConnectPlan.Unselected?"先从电脑找到的输入或右侧选择使用方案。":picked==null?"没有就绪的输入。确认手柄开机、无线接收器已连接后重新检测；仍找不到请直接导出诊断。":
                needsQR?"下一步：连接手机。配对后会复核设备，不会改为手柄转向。":ConnectionPlan.Detail(map);
            if(selected==ConnectPlan.Kp40MappedExperiment&&!loading&&picked==null&&found?.MappedFailure?.Length>0)hint.Text=found.MappedFailure;
        }
        void UpdateDashboard(object sender,RoutedEventArgs e)
        {
            // Automation uses TogglePattern, which changes IsChecked without raising Click.
            if(syncingDashboard||dead||busy||selected is ConnectPlan.Saved or ConnectPlan.Kp40MappedExperiment)return;
            dash=display.IsChecked==true; auto=false; pending=null; Draw();
        }
        display.Checked+=UpdateDashboard;
        display.Unchecked+=UpdateDashboard;
        async void Scan()
        {
            if(dead||busy)return;
            scan?.Cancel(); var request=new CancellationTokenSource();scan=request;
            if (!verifying) inputReport.CapturePreflightFailure();
            loading=true;Draw();
            try
            {
                var (now,ports)=await Task.Run(()=>(Probe(request.Token),
                    verifying?Array.Empty<(string Name,string Desc)>():ReadHomeExternalInventory(saved)),request.Token);
                if(dead||scan!=request)return;
                external=ports;found=now;loading=false;
                if (!verifying) inputReport.CapturePreflight(now);
                var proposed=Offer(selected);
                if(pending!=null)
                {
                    bool safe = proposed!=null && proposed==pending.Ticket && (pending.Plan!=ConnectPlan.Saved || Profiles.SameDevices(saved,pending.Layout));
                    if(!safe){auto=false; reselect=true; message="配对或授权期间设备或分配已变。请重新选择；没有启动。";}
                    if(safe && proposed.Kind==HomeInputKind.Xbox) {auto=false; message="XInput 仅提供插槽编号；请确认仍是原手柄，再点开始。";}
                }
                if(picked!=null && proposed!=picked) {reselect=true;auto=false;message="所选输入已变化，请重新选择。";}
                picked = reselect?null:proposed;
                Draw();
                if(auto && picked!=null && !reselect) {auto=false;_=Dispatcher.InvokeAsync(()=>Confirm());}
            }
            catch(OperationCanceledException){}
            catch{if(!dead&&scan==request){if (!verifying) inputReport.CapturePreflightFailure();loading=false;found=null;picked=null;message="设备读取未完成。请重新检测。";Draw();}}
            finally{if(scan==request)scan=null;request.Dispose();}
        }
        async void Confirm()
        {
            if(dead||busy||loading||reselect||noImplicit||picked==null)return;
            var expected=picked; var plan=selected; var layout=Layout(); var topology=generation;
            busy=true;Draw();
            try
            {
                if (!verifying) inputReport.CapturePreflightFailure();
                var now=await Task.Run(()=>Probe(CancellationToken.None));
                if(dead)return;
                if (!verifying) inputReport.CapturePreflight(now);
                if(plan==ConnectPlan.Saved)store.VerifyDevicesUnchanged(saved);
                if(topology!=generation || ConnectionPlan.Resolve(plan,layout,now)!=expected)
                {found=now;picked=null;reselect=true;message="输入已变化。请重新选择，没有启动。";return;}
                var next=new PendingConnect(plan,layout,expected);
                if(layout.Steering==Source.G7 && expected.Kind==HomeInputKind.G7 && AdminNeeded())
                {
                    if(phoneHost!=null||engine.Busy||changingHost||RoutingCleanupUnconfirmed)
                    {message="请先安全停止并关闭配对，再切换管理员窗口。";return;}
                    ServiceAccess.RelaunchElevated("--connect-devices",G7Receipt(next,saved));
                    closing=true; dialog.Close();Close();return;
                }
                accepted=next;dialog.Close();
            }
            catch(Exception e){message=Engine.Friendly(e);}
            finally{busy=false;Draw();}
        }
        var hotplug = new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(350)};
        HwndSource subscription=null;
        IntPtr DeviceChange(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled)
        {
            if(msg==0x0219){generation++;if(!busy){loading=true;Draw();hotplug.Stop();hotplug.Start();}}
            return IntPtr.Zero;
        }
        hotplug.Tick+=(_,_)=>{hotplug.Stop();Scan();};
        dialog.SourceInitialized+=(_,_)=>{subscription=PresentationSource.FromVisual(dialog) as HwndSource;subscription?.AddHook(DeviceChange);};
        dialog.Loaded+=(_,_)=>Scan();
        dialog.Closed+=(_,_)=>{dead=true;scan?.Cancel();hotplug.Stop();subscription?.RemoveHook(DeviceChange);};
        Draw();homeConnectOpen=true;
        try{ShowOwnedDimmed(dialog);}finally{homeConnectOpen=false;}
        if(closing)return;
        if(showReport){if(!verifying)ShowInputReport();return;}
        if(custom){Navigate("devices");return;}
        if(accepted==null)return;
        if(phoneHost!=null && (phoneHost.Steering!=(accepted.Layout.Steering==Source.Phone) ||
            Map.Dashboard!=accepted.Layout.Dashboard || (Map.Pedals==Source.None)!=(accepted.Layout.Pedals==Source.None) ||
            phoneHost.TouchPedals!=accepted.Layout.PhonePedals || phoneHost.TouchButtons!=accepted.Layout.PhoneButtons ||
            phoneHost.HandheldRange!=(accepted.Layout.PhoneHandheld?GameProfile.PhoneHandheldRange:0)))
        {Banner("当前手机连接的用途与新方案不同。请先关闭手机配对，再启用新方案。");return;}
        if(accepted.Layout.IsKp40Trial&&phoneHost!=null){Banner("请先关闭手机配对。北通映射不提供物理角度仪表。");return;}
        homeRunMap=accepted.Layout;
        isolationTicket=accepted.Ticket;
        Rebuild();
        // Test callbacks intercept only network listen and driving, not navigation,
        // route application or creation of the real pairing panel.
        bool VerificationBoundary()
        {
            if(!verifying||homeSelectedFixture==null)return false;
            LastConnectionMapForTest=Map;
            homeSelectedFixture(accepted.Ticket);return true;
        }
        if(homeRunMap.Steering==Source.Phone&&!ReadPhoneSteering())
        {
            resumeAfterPhonePair=accepted.Ticket;pairedPlan=accepted;OpenPhonePanel();
            if(VerificationBoundary())return;
            if(selectedLan!=null && phoneHost==null)_=StartPhone();
            return;
        }
        if(VerificationBoundary())return;
        try{BeginHardware(true,accepted.Ticket.Kind is HomeInputKind.Phone or HomeInputKind.Configured?null:accepted.Ticket,accepted.Plan==ConnectPlan.Saved);}
        catch(Exception e){Banner(Engine.Friendly(e));}
    }

    internal static bool Verify1004Receipt(HomeInputTicket ticket)
    {
        var layout=DeviceMap.Default;
        var hint=G7Receipt(new PendingConnect(ConnectPlan.G7,layout,ticket),layout);
        return ParseG7Receipt(hint,layout)?.Ticket==ticket &&
            ParseG7Receipt(hint.Replace(":1004:-1:",":1004:-2:"),layout)==null;
    }

    // Receipt is a bounded *hint*, not authority. Program accepts it only in an
    // already authenticated single-instance handoff; the picker reads live proof again.
    private static string MapStamp(DeviceMap map) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(map)));
    private static string G7Receipt(PendingConnect pick, DeviceMap saved) =>
        string.Join(":",pick.Plan==ConnectPlan.Saved?"S":"G",pick.Layout.Dashboard==Source.Phone?"1":"0",
            pick.Ticket.Product.ToString("X4"),pick.Ticket.Slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
            pick.Ticket.Root, MapStamp(saved));
    private static PendingConnect ParseG7Receipt(string value, DeviceMap saved)
    {
        if(value.Length>160 || value.Split(':') is not [var mode,var dash,var pid,var slot,var root,var stamp] ||
            mode is not ("S" or "G") || dash is not ("1" or "0") || pid is not ("1004" or "109C") ||
            !G7Probe.TargetIdentity.ValidFingerprint(root) || stamp!=MapStamp(saved) ||
            !int.TryParse(slot,out int n) || (pid=="1004" ? n is <-1 or >3 : n!=-1))return null;
        var plan=mode=="S"?ConnectPlan.Saved:ConnectPlan.G7;
        var map=ConnectionPlan.Layout(plan,saved,dash=="1");
        if(map.Steering!=Source.G7 || (map.Dashboard==Source.Phone)!=(dash=="1"))return null;
        return new(plan,map,new(HomeInputKind.G7,root,Convert.ToUInt16(pid,16),n));
    }
}
