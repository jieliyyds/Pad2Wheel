using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Input;
using G7Pro.Extensions;
using Pin = G7Pro.RoutingDraft.Pin;
using Link = G7Pro.Extensions.Binding;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private RoutingDraft draft;
    // A homepage choice may still be in memory after stopping. Device editing
    // affects the saved assignment, never that one-run layout.
    private DeviceMap EditingBaseline => sampleMap ?? store.Devices;
    private DeviceMap Work => draft?.Value ?? EditingBaseline;
    private Role focusRole = Role.Steering;
    private Pin wire;
    private readonly Dictionary<string, Pin> sourceSelections = [];
    private readonly List<(Role role, TextBlock label, bool changed, bool incomplete)> roleStatus = [];
    private readonly List<FrameworkElement> routeCues = [];
    private DeviceMap beforeEdit;
    private HashSet<(Role Role,int Slot)> savedRouteCue;
    private readonly List<MechanicalTrace> pathTraces=[];
    private void ClearPathTraces()
    {
        foreach(var trace in pathTraces)trace.Clear();
        pathTraces.Clear();
    }
    private void RegisterTrace(MechanicalTrace trace)
    {
        try
        {
            pathTraces.RemoveAll(x=>!x.IsLoaded);
            pathTraces.Add(trace);
            trace.Play();
        }
        catch(Exception error)
        {
            // Visual failure must never abort or alter a real discovery/save.
            System.Diagnostics.Debug.WriteLine(error);
            trace.Clear();
            pathTraces.Remove(trace);
        }
    }
    private string historyCue;
    private Border draftReceiptGlow;

    // One low-cost compositor fade on the changed sockets, never on a card,
    // frame, live value or hit target. There is no timer or delayed action.
    private void CueRoute(Canvas host, double x, double y, double width, double height, bool round)
    {
        if (!CanAnimateCockpit()) return;
        var mark = new Border
        {
            BorderBrush = colors.Accent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(round ? width / 2 : 2),
            IsHitTestVisible = false, Opacity = 0
        };
        Add(host, mark, x, y, width, height);
        routeCues.Add(mark);
        mark.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.92, 0, TimeSpan.FromMilliseconds(310))
        {
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
        });
    }

    private void StopCues()
    {
        foreach (var mark in routeCues) mark.BeginAnimation(OpacityProperty, null);
        routeCues.Clear();
        ClearPathTraces();
    }

    private void DrawEdit(DeviceMap before, string history = null)
    {
        beforeEdit = before;
        try { Rebuild(); }
        finally { beforeEdit = null; }
        historyCue = history;
        RefreshDevices(Snapshot);
    }
    private double sourceOffset, slotsOffset;
    private Button saveDraft, saveHelp, enableDraft;
    private Border draftNotice;
    private System.Windows.Threading.DispatcherTimer draftNoticeTimer;
    private bool inDiagram;
    private string pendingFocus;
    private TextBlock draftNote;
    private readonly Role[] driveRoles = [Role.Steering, Role.Pedals, Role.Buttons, Role.Auxiliary, Role.Dashboard];

    private void Stage(DeviceMap next)
    {

        var before = Work;
        draft.Stage(next);
        editingSource = null;
        wire = null;
        DrawEdit(before);
    }

    private enum DraftLeaveChoice { Stay, Save, Discard }
    private bool LeaveDraft(bool exiting=false)
    {
        var pending=draft;
        if(pending?.Dirty!=true)
        {
            // If safety-stop is canceled, keep even clean undo history.
            // Normal navigation never calls this for clean history.
            if(!exiting)ClearDraftForLeave();
            return true;
        }
        var shownValue=pending.Value;
        var popup=Dialog("设备方案尚未保存",620,260);
        if(IsVisible)popup.Owner=this;
        var body=(Canvas)popup.Content;
        Add(body,Text("当前修改仍是草稿，已生效的设备分配没有被修改。",18,strong:true),24,67,566,36);
        Add(body,Text(exiting?"退出前请选择如何处理草稿。":"离开当前页面前请选择如何处理草稿。",15,colors.Muted),
            24,109,566,28);
        string reason=DraftSaveReason(out var safeAction);
        bool canSave=reason==null||safeAction!=null;
        var note=Text(canSave?(reason??"保存：先核对改动，确认保存成功后才离开。") :
            "暂时不能保存："+reason,14,canSave?colors.Muted:colors.Warm);
        Add(body,note,24,144,570,47);
        DraftLeaveChoice choice=DraftLeaveChoice.Stay;
        void Select(DraftLeaveChoice selectedChoice)
        {
            if(selectedChoice!=DraftLeaveChoice.Stay &&
                (!ReferenceEquals(draft,pending)||!ReferenceEquals(pending.Value,shownValue)))
            { note.Text="草稿内容已变化，请继续编辑后重新核对。";return; }
            if(selectedChoice==DraftLeaveChoice.Discard&&DraftTransition)
            { note.Text="当前仍在切换设备或释放资源，请稍候，再决定是否放弃。";return; }
            choice=selectedChoice;
            popup.Close();
        }
        var stay=PitAction(body,"继续编辑",()=>Select(DraftLeaveChoice.Stay),24,199,174,42);
        Identify(stay,"draft-leave-stay");
        stay.IsDefault=true;
        var discard=PitAction(body,"放弃修改并离开",()=>Select(DraftLeaveChoice.Discard),218,199,174,42);
        if(exiting)discard.Content="放弃修改并退出";
        discard.Foreground=colors.Warm;
        discard.IsEnabled=!DraftTransition;
        Identify(discard,"draft-leave-discard");
        var save=PitAction(body,exiting?"保存并退出":"保存并离开",()=>Select(DraftLeaveChoice.Save),412,199,184,42,true);
        save.IsEnabled=canSave;
        if(!canSave){save.ToolTip=reason;ToolTipService.SetShowOnDisabled(save,true);}
        Identify(save,"draft-leave-save");
        popup.Loaded+=(_,_)=>stay.Focus();
        popup.ShowDialog();
        // Close, Escape, and default focus all mean stay. Save opens the
        // existing review/consent flow: no implicit write or automatic restart.
        if(choice==DraftLeaveChoice.Stay)return false;
        if(choice==DraftLeaveChoice.Save)
        {
            if(!ReviewDraft(false)||draft?.Dirty==true)return false;
        }
        // A choice to discard on exit is provisional until the safety-stop
        // dialog actually closes the process. Canceling that second dialog
        // must not destroy unsaved work.
        if(!exiting||choice==DraftLeaveChoice.Save)ClearDraftForLeave();
        return true;
    }

    private void ClearDraftForLeave()
    {
        draft=null;
        inspectorOpen=false;
        wire=editingSource=null;
        DismissDraftSaveNotice();
    }

    private void ResolveDraftLock() => ReviewDraft();

#if P2W_HOME_CONNECTION_VERIFY
    private Func<bool> draftRunFixture, draftPairFixture;
    private Func<Task<StopReport>> draftStopFixture;
    private Func<Task> draftCloseFixture;
#endif
    private bool routingCleanupFailed;
    private bool RoutingCleanupUnconfirmed => routingCleanupFailed || engine.CleanupUnconfirmed;
    private const string CleanupUnconfirmedText =
        "上次停止或关闭配对未确认完成。本次没有保存，草稿已保留。请先安全退出并重新打开软件。";

    private bool DraftRunActive =>
#if P2W_HOME_CONNECTION_VERIFY
        draftRunFixture?.Invoke() ??
#endif
        engine.Busy;
    private bool DraftPairActive =>
#if P2W_HOME_CONNECTION_VERIFY
        draftPairFixture?.Invoke() ??
#endif
        phoneHost != null;
    private Task<StopReport> StopDraftRun() =>
#if P2W_HOME_CONNECTION_VERIFY
        draftStopFixture?.Invoke() ??
#endif
        engine.Stop();
    private Task CloseDraftPair() =>
#if P2W_HOME_CONNECTION_VERIFY
        draftCloseFixture?.Invoke() ??
#endif
        ClosePairingForDraftCommit();

    private async Task ClosePairingForDraftCommit()
    {
        if (phoneHost is not { } owned) return;
        changingHost = true;
        try
        {
            await owned.StopAsync();
            if (!ReferenceEquals(phoneHost, owned))
                throw new InvalidOperationException("正在关闭的手机连接已经改变。本次未保存，草稿已保留。");
            phoneHost = null;
            raceEnabled = false;
        }
        finally { changingHost = false; }
    }

    private bool DraftTransition => changingHost || clearing || isolationBusy || engine.ReleasingExternal ||
        !portPreviewClosed.IsCompleted;
    private string DraftSaveReason(out string action)
    {
        action = null;
        if (!Profiles.SameDevices(draft.Original, EditingBaseline)) return "已保存的设备配置变了，草稿已保留。";
        if (draft.Error != null) return draft.Error;
        if (RoutingCleanupUnconfirmed) return CleanupUnconfirmedText;
        if (DraftTransition) return "正在切换连接或等待资源释放，请稍候再保存。";
        if (DraftRunActive || DraftPairActive)
        {
            action = "核对并保存";
            return DraftRunActive && DraftPairActive ? "确认后会先安全停止底座、关闭手机配对，再保存。" :
                DraftRunActive ? "确认后会先安全停止底座，再保存。" : "确认后会先关闭手机配对，再保存。";
        }
        return null;
    }

    private void DismissDraftSaveNotice()
    {
        draftNoticeTimer?.Stop();
        draftNoticeTimer = null;
        if (draftNotice?.Parent is System.Windows.Controls.Panel parent) parent.Children.Remove(draftNotice);
        draftNotice = null;
    }

    private void ShowDraftSaveNotice(string reason, string action)
    {
        DismissDraftSaveNotice();
        var body = new Canvas { Width = 446, Height = 132 };
        draftNotice = new Border
        {
            Background = colors.Panel, BorderBrush = colors.Warm, BorderThickness = new Thickness(3, 1, 1, 1),
            CornerRadius = new CornerRadius(10), Child = body
        };
        var warning = Text("暂时不能保存", 18, colors.Warm, strong: true);
        Add(body, warning, 16, 12, 352, 29);
        Add(body, Text(reason, 15, colors.Ink), 16, 45, 406, 49);
        var close = PitAction(body, "×", DismissDraftSaveNotice, 397, 8, 40, 35);
        close.ToolTip = "关闭保存提示";
        AutomationProperties.SetName(close, "关闭保存提示");
        Identify(close, "save-notice-close");
        if (action != null)
            Identify(PitAction(body, action, () =>
            {
                DismissDraftSaveNotice();
                if (DraftSaveReason(out var current) is { } next)
                {
                    if (current == action) ResolveDraftLock();
                    else ShowDraftSaveNotice(next, current);
                }
            }, 266, 90, 168, 32), "save-notice-action");
        System.Windows.Controls.Panel.SetZIndex(draftNotice, 99);
        Add(canvas, draftNotice, 1105, 95, 451, 134);
        AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(warning, "暂时不能保存：" + reason);
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(warning)
            ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        draftNoticeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        draftNoticeTimer.Tick += (_, _) => DismissDraftSaveNotice();
        draftNoticeTimer.Start();
    }

    private void ReviewDraft() => ReviewDraft(false);
    private bool ReviewDraft(bool enable)
    {
        var pending = draft;
        if (pending?.Dirty != true)
        {
            if(enable && pending!=null && !Locked && pending.Value.CanStart)
            { hasCustomLaunch=true; if(Navigate("home"))OpenHomeConnections(); }
            return true;
        }
        var proposed=pending.Value;
        if (DraftSaveReason(out var action) is { } reason && action == null)
        {
            ShowDraftSaveNotice(reason, null);
            return false;
        }
        try { store.VerifyDevicesUnchanged(pending.Original); }
        catch (InvalidOperationException error) { ShowDraftSaveNotice(error.Message, null); return false; }
        DismissDraftSaveNotice();
        var popup = Dialog("保存分配  /  核对变化", 760, 536);
        var body = (Canvas)popup.Content;
        var description = Text("仅更新本软件的设备分配。不会修改驱动或游戏文件，不会自动重启。", 16);
        Add(body, description, 24, 72, 710, 55);
        var items = new StackPanel();
        foreach (var source in DeviceMap.Supported.Where(d => pending.Original.Has(d) != pending.Value.Has(d)))
            items.Children.Add(Text((pending.Value.Has(source) ? "添加  " : "移除  ") + DeviceName(source), 16));
        foreach (var port in pending.Value.Hardware.Ports.Except(pending.Original.Hardware.Ports))
            items.Children.Add(Text("登记  " + PortName(port) + "，保存后请到底座确认身份。", 16));
        foreach (var port in pending.Original.Hardware.Ports.Except(pending.Value.Hardware.Ports))
            items.Children.Add(Text("移除  " + PortName(port), 16));
        foreach (var change in RoutingDraft.Changes(pending.Original, pending.Value))
        {
            var t = Text(change, 15);
            t.Margin = new Thickness(0, 4, 0, 6);
            items.Children.Add(t);
        }
        if (items.Children.Count == 0) items.Children.Add(Text("仅更新设备库，当前输出分配不变。", 16, colors.Muted));
        Add(body, Scroller(items), 24, 130, 702, 266);
        var status = Text("", 14, colors.Warm);
        Add(body, status, 24, 402, 697, 56);
        var back = PitAction(body, "返回编辑", popup.Close, 411, 464, 128);
        Identify(back, "back-review");
        Button confirm = null;
        bool underway = false, committed=false;
        bool stopShown = DraftRunActive, closeShown = DraftPairActive;
        void RefreshConsent()
        {
            stopShown = DraftRunActive; closeShown = DraftPairActive;
            confirm.Content = stopShown ? "安全停止并保存" : closeShown ? "关闭配对并保存" : "确认保存";
            if(enable) confirm.Content = stopShown ? "停止、保存并启用" : closeShown ? "关闭配对、保存并启用" : "保存并启用";
            AutomationProperties.SetName(confirm, (string)confirm.Content);
            description.Text = stopShown && closeShown ? "确认后会先回中并释放输出、关闭手机配对，再保存分配。不自动重启。" :
                stopShown ? "确认后会先回中并释放输出，再保存分配。不自动重启。" :
                closeShown ? "确认后会先关闭手机配对，再保存分配。不自动重连。" :
                "仅更新本软件的设备分配。不会修改驱动或游戏文件，不会自动重启。";
            if(enable) description.Text = (stopShown || closeShown ? "先安全停止当前连接，再保存。": "保存这份分配。") + "保存成功后按这份方案启动；手机未连接时进入扫码。";
        }
        popup.Closing += (_, e) => e.Cancel = underway;
        confirm = PitAction(body, "", async () =>
        {
            if (underway) return;
            if (RoutingCleanupUnconfirmed)
            { status.Text = CleanupUnconfirmedText; return; }
            if (!ReferenceEquals(draft, pending) || !ReferenceEquals(pending.Value,proposed) || DraftTransition)
            { status.Text = "连接仍在切换或草稿已变动，暂未写入。"; return; }
            if (DraftRunActive && !stopShown || DraftPairActive && !closeShown)
            {
                RefreshConsent();
                status.Text = "连接状态刚发生变化。请确认新的操作后再继续。";
                return;
            }
            underway = true;
            confirm.IsEnabled = back.IsEnabled = false;
            clearing = true;
            try
            {
                store.VerifyDevicesUnchanged(pending.Original);
                if (DraftRunActive)
                {
                    status.Text = "正在安全停止底座…";
                    try
                    {
                        var stopped = await StopDraftRun();
                        if (!stopped.Confirmed || DraftRunActive || engine.ReleasingExternal)
                            throw new InvalidOperationException(CleanupUnconfirmedText);
                    }
                    catch { routingCleanupFailed = true; throw new InvalidOperationException(CleanupUnconfirmedText); }
                }
                if (DraftPairActive)
                {
                    status.Text = "正在关闭手机配对…";
                    try
                    {
                        await CloseDraftPair();
                        if (DraftPairActive) throw new InvalidOperationException(CleanupUnconfirmedText);
                    }
                    catch { routingCleanupFailed = true; throw new InvalidOperationException(CleanupUnconfirmedText); }
                    pairingOpen = pairingFromDraft = closeOnPair = false;
                    resumeAfterPhonePair = null;
                }
                if (RoutingCleanupUnconfirmed) throw new InvalidOperationException(CleanupUnconfirmedText);
                if(!ReferenceEquals(draft,pending)||!ReferenceEquals(pending.Value,proposed))
                    throw new InvalidOperationException("草稿已变动，本次没有写入，请返回重新核对。");
                pending.Commit(store, DraftRunActive || DraftPairActive || changingHost || isolationBusy ||
                    engine.ReleasingExternal || !portPreviewClosed.IsCompleted);
                committed=true;
                draft = null;
                homeRunMap = null;
                resumeAfterPhonePair = null;
                pairingOpen = pairingFromDraft = closeOnPair = false;
                inspectorOpen = false;
                wire = editingSource = null;
            }
            catch (Exception failure)
            {
                status.Text = failure is InvalidOperationException or G7Probe.UserIssue ? failure.Message :
                    "操作未完成，本次没有保存，草稿已保留。";
                RefreshConsent();
            }
            finally
            {
                clearing = underway = false;
                confirm.IsEnabled = back.IsEnabled = true;
            }
            if (!committed) return;
            // A successful commit alone earns a path trace. An unchanged or
            // removed socket never invents a route. The cue is display-only.
            savedRouteCue=null;
            if(!enable)
            {
                try
                {
                    savedRouteCue=RoutingDraft.Sockets.Where(x=>x.Changed(pending.Original,proposed)&&x.Origins(proposed).Length>0)
                        .Select(x=>(x.Role,x.Slot)).ToHashSet();
                }
                catch(Exception error) { System.Diagnostics.Debug.WriteLine(error); }
            }
            popup.Close();
            Rebuild();
            // List mode has no wiring canvas; do not replay this cue if the user
            // navigates to the diagram after the save.
            savedRouteCue=null;
            historyCue = "设备分配已保存";
            RefreshDevices(Snapshot);
            if(!enable)
            {
                var receipt=draftReceiptInk;
                _=Dispatcher.InvokeAsync(()=>
                {
                    if(ReferenceEquals(receipt,draftReceiptInk)&&historyCue=="设备分配已保存"&&CanAnimateCockpit())
                    {
                        CockpitPolish.Pulse(draftReceiptGlow,true,520,.82);
                        receipt?.Play(MotionInk.Scene.Receipt,colors.Ready);
                    }
                },System.Windows.Threading.DispatcherPriority.Loaded);
            }
            if(enable) { hasCustomLaunch=true; if(Navigate("home"))_=Dispatcher.InvokeAsync(()=>OpenHomeConnections()); }
        }, 552, 464, 181, 44, true);
        Identify(confirm, "confirm-save");
        RefreshConsent();
        if (IsVisible) { popup.Owner = this; popup.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
#if P2W_HOME_CONNECTION_VERIFY
        if (verifying && draftRunFixture != null) { popup.ShowActivated = false; popup.Opacity = 0; }
#endif
        popup.ShowDialog();
        return committed;
    }

    private void Devices()
    {
        DismissDraftSaveNotice();
        if (draft != null && !draft.Dirty && !Profiles.SameDevices(draft.Original, EditingBaseline)) draft = null;
        draft ??= new RoutingDraft(EditingBaseline) { Diagram = inDiagram };
        roleStatus.Clear();
        historyCue = null;
        PitTitle("02", "设备与通道", "在这里分配来源，连接和校准在底座。");
        sessionCaption.Width = 489;
        PitAction(canvas, "常用预设  ▾", Presets, 757, 34, 136, 41);
        var toggle = PitAction(canvas, "", SwitchView, 914, 34, 198, 41);
        Identify(toggle, draft.Diagram ? "roles" : "graph");
        toggle.ToolTip = draft.Diagram ? "切换到按用途编辑" : "切换到连线编辑";
        AutomationProperties.SetName(toggle, (string)toggle.ToolTip);
        toggle.Background = colors.Recess;
        toggle.BorderBrush = colors.Edge;
        var mode = new Canvas { Width = 183, Height = 35 };
        toggle.Content = mode;
        Add(mode, Text("连线编辑", 15, draft.Diagram ? colors.Ink : colors.Muted, strong: true), 18, 6, 94, 24);
        Add(mode, SwitchTrack(draft.Diagram), 120, 7, 44, 22);
        PitAction(canvas, "设备库   " + (DeviceMap.Supported.Count(Work.Has) + Work.Hardware.Ports.Length), LibraryPanel, 1140, 34, 173, 41);
        PitAction(canvas, "＋  添加设备", AddDevice, 1330, 31, 228, 47, true);
        if (draft.Diagram) DrawBoard();
        else RoleRail();
        if (draft.Diagram && editingSource != null) SourceInspector(editingSource);
        else if (!draft.Diagram || inspectorOpen) Inspector();
        var bar = Panel(canvas, 42, 730, 1516, 72);
        AnchorY((FrameworkElement)bar.Parent);
        // Confirm the persisted assignment beside its receipt, never on the now-disabled Save button.
        draftReceiptGlow = new Border { IsHitTestVisible=false, Opacity=0, CornerRadius=new CornerRadius(4),
            Background=CockpitPolish.Tint(colors.Good,24), BorderBrush=colors.Good, BorderThickness=new Thickness(2,0,0,0) };
        Add(bar,draftReceiptGlow,13,15,532,42);
        draftReceiptInk=new MotionInk();
        Add(bar,draftReceiptInk,13,15,532,42);
        draftNote = Text("", 15, colors.Muted);
        draftNote.TextWrapping = TextWrapping.NoWrap;
        Add(bar, draftNote, 24, 24, 932, 28);
        var reset = PitAction(bar, "放弃草稿", () => History(0), 785, 15, 112, 42);
        reset.Background = reset.BorderBrush = Brushes.Transparent;
        var undo = PitAction(bar, "撤销", () => History(-1), 904, 15, 82, 42);
        var redo = PitAction(bar, "重做", () => History(1), 993, 15, 82, 42);
        saveHelp = PitAction(bar, "", ResolveDraftLock, 573, 15, 201, 42);
        saveDraft = PitAction(bar, "仅保存", ReviewDraft, 1100, 13, 129, 46);
        enableDraft = PitAction(bar, "保存并启用", () => ReviewDraft(true), 1240, 13, 251, 46,true);
        Identify(enableDraft,"save-enable");
        Identify(undo, "undo"); Identify(redo, "redo"); Identify(reset, "reset"); Identify(saveDraft, "save");
        Identify(saveHelp, "save-unlock");
        undo.ToolTip = "撤销上一步  Ctrl+Z"; redo.ToolTip = "重做  Ctrl+Y";
        reset.IsEnabled = draft.CanUndo || draft.CanRedo;
        undo.IsEnabled = draft.CanUndo;
        redo.IsEnabled = draft.CanRedo;
        saveDraft.IsEnabled = draft.Dirty;
        enableDraft.IsEnabled = Work.CanStart && (draft.Dirty || !Locked);
        var id = pendingFocus;
        pendingFocus = null;
        if (id != null && !verifying)
        {
            var current = canvas;
            Dispatcher.InvokeAsync(() =>
            {
                if (current == canvas && FindById(current, id) is FrameworkElement element) element.Focus();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void SwitchView()
    {
        inDiagram = draft.Diagram = !draft.Diagram;
        ClearSelection(draft.Diagram ? "roles" : "graph");
    }

    private void History(int step)
    {
        if (step < 0 && !draft.CanUndo || step > 0 && !draft.CanRedo) return;
        var before = Work;
        if (step < 0) draft.Undo();
        else if (step > 0) draft.Redo();
        else draft.Reset();
        // Keep the role inspector open; undo should not move the entire graph.
        wire = editingSource = null;
        pendingFocus = step < 0 && draft.CanUndo ? "undo" : step > 0 && draft.CanRedo ? "redo" :
            draft.CanRedo ? "redo" : draft.CanUndo ? "undo" : draft.Diagram ? "roles" : "graph";
        DrawEdit(before, step < 0 ? "已撤销" : step > 0 ? "已重做" : "已放弃草稿");
    }
    private void ClearSelection(string id)
    {
        inspectorOpen = false;
        wire = editingSource = null;
        pendingFocus = id;
        Rebuild();
    }
    private void PitKeyDown(object sender, KeyEventArgs e)
    {
        if (page != "devices" || draft == null) return;
        if (cancelPointer != null)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CancelPointer(); }
            return;
        }
        if (e.Key == Key.Escape && (wire != null || inspectorOpen || editingSource != null))
        {
            e.Handled = true;
            ClearSelection("roles");
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y)
        {
            e.Handled = true;
            History(e.Key == Key.Z ? -1 : 1);
        }
    }

    private static void Identify(FrameworkElement e, string id) => AutomationProperties.SetAutomationId(e, id);
    private static FrameworkElement FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement f && AutomationProperties.GetAutomationId(f) == id) return f;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindById(VisualTreeHelper.GetChild(root, i), id) is { } result) return result;
        return null;
    }

    private void LibraryPanel()
    {
        var dialog = Dialog("设备库  /  已添加的来源", 612, 424);
        var body = (Canvas)dialog.Content;
        int y = 72;
        foreach (var src in DeviceMap.Supported.Where(Work.Has))
        {
            Add(body, Text(DeviceName(src), 17, strong: true), 26, y, 405, 28);
            Add(body, Text(Capabilities(src), 14, colors.Muted), 26, y + 28, 405, 25);
            PitAction(body, "移除", () => { dialog.Close(); RemoveDevice(src); }, 457, y, 127);
            y += 68;
        }
        PitAction(body, "串口、HID 与本机桥接  /  " + Work.Hardware.Ports.Length + " 台  ›",
            () => { dialog.Close(); PortsPanel(); }, 26, 288, 558);
        Add(body, Text("这里不连接硬件。先保存登记，再到底座读取外设身份。", 15, colors.Muted), 26, 352, 556, 52);
        dialog.ShowDialog();
    }

    private void PickRole(Role role)
    {
        if (focusRole != role) slotsOffset = 0;
        focusRole = role;
        wire = editingSource = null;
        inspectorOpen = draft.Diagram;
        pendingFocus = draft.Diagram ? "target-" + role + "-" + (role == Role.Pedals ? 1 : 0) : "role-" + role;
        Rebuild();
    }

    private void RoleRail()
    {
        var rail = Panel(canvas, 42, 112, 480, 601);
        PitSection(rail, "01", "驾驶输入");
        StretchPanel(rail);
        var output = PitAction(rail, "vJoy 轴键  ›", ShowOutputs, 324, 18, 128, 39);
        output.Background = output.BorderBrush = Brushes.Transparent;
        output.ToolTip = "查看生效中的 3 轴与 14 键";
        int y = 77;
        int rowIndex = 0;
        foreach (var role in driveRoles)
        {
            if (role == Role.Dashboard)
            {
                Add(rail, new Border { Background = colors.Edge }, 27, y + 5, 424, 1);
                Add(rail, Text("显示设备   /   不占用轴或按键", 15, colors.Muted), 29, y + 18, 383, 30);
                foreach (var leaf in rail.Children.OfType<FrameworkElement>().TakeLast(2)) AnchorY(leaf, .78);
                y += 54;
            }
            bool active = focusRole == role;
            var row = PitAction(rail, RoleName(role), () => PickRole(role), 16, y, 448, 78);
            AnchorY(row, (rowIndex++ + .4) / 5);
            row.Padding = new Thickness(0);
            Identify(row, "role-" + role);
            row.BorderBrush = active ? colors.Accent : Brushes.Transparent;
            row.Background = active ? colors.Recess : colors.Panel;
            AutomationProperties.SetName(row, RoleName(role) + "：" + Description(role));
            var content = new Canvas { Width = 444, Height = 75 };
            row.Content = content;
            Add(content, Symbol(role, active ? colors.Accent : colors.Muted), 14, 14, 47, 47);
            Add(content, Text(RoleName(role), 18, strong: true), 77, 11, 224, 29);
            var sub = Text(Short(Description(role), 27), 14, colors.Muted);
            sub.ToolTip = Description(role);
            Add(content, sub, 77, 41, 321, 26);
            var badge = Text("", 14, colors.Muted, align: TextAlignment.Right);
            bool Affected(DeviceMap prior) => RoutingDraft.Sockets.Any(s => s.Role == role && s.Changed(prior, Work));
            roleStatus.Add((role, badge, Affected(draft.Original), role == Role.Pedals && draft.Error != null));
            if (beforeEdit != null && Affected(beforeEdit)) CueRoute(content, 8, 12, 59, 51, false);
            Add(content, badge, 247, 14, 151, 26);
            Add(content, Text("›", 24, active ? colors.Accent : colors.Muted), 413, 20, 19, 34);
            y += 84;
        }
    }
    private string Description(Role role)
    {
        if (Work[role] == Source.None) return role == Role.Auxiliary ? AuxiliarySummary(Work) : role == Role.Steering ? "请选择来源" : "未分配";
        string src = Work[role] == Source.External ? string.Join(" + ", Work.Hardware.Routes.Where(r => r.Role == role)
            .Select(b => b.Device == Link.XInput ? "手柄扳机" : b.Device).Distinct()) : DeviceName(Work[role]);
        return role switch { Role.Steering => src + "  →  X", Role.Pedals => src + "  →  Y / Z", _ => src };
    }

    private Brush StateBrush(string tone) => tone switch { "warn" => colors.Warm, "bad" => colors.Bad, "good" => colors.Good, _ => colors.Muted };

    private void RefreshDevices(Telemetry view)
    {
        if (page != "devices" || draft == null) return;
        bool stale = !Profiles.SameDevices(draft.Original, EditingBaseline);
        var pairing = phoneHost;
        string blockReason = DraftSaveReason(out var action);
        saveDraft.IsEnabled = draft.Dirty;
        enableDraft.IsEnabled = Work.CanStart && (draft.Dirty || !Locked);
        bool showHelp = draft.Dirty && action != null;
        saveHelp.Visibility = showHelp ? Visibility.Visible : Visibility.Collapsed;
        saveHelp.Content = action;
        draftNote.Width = showHelp ? 535 : 735;
        foreach (var (role, label, changed, incomplete) in roleStatus)
        {
            var state = RoutingDraft.State(Work, role, view, phoneHost?.Connected == true, phoneHost?.HasPaired == true, phoneHost != null);
            if (changed) state = ("草稿", "warn");
            if (incomplete) state = (draft.Diagram ? "待连线" : "分配不完整", "bad");
            Set(label, state.Label, StateBrush(state.Tone));
        }
        string note = blockReason ??
            (wire != null ? "已选  " + PinName(wire) + "   →   选择高亮的兼容通道。再点来源或取消可退出。" :
            store.InvalidDevices ? "原设备配置无效，未启用。请重新分配并确认保存。" :
            (Work.UsesPad ? "驾驶使用 XInput 扳机 / 按键" : "驾驶不依赖 XInput") + (Work.CanStart ? "" : "   ·   尚未指定转向"));
        Set(draftNote, (historyCue == null ? "" : historyCue + "   ·   ") + (draft.Dirty ? "●  草稿未保存" : "当前生效") + "   /   " + note,
            stale || draft.Error != null || store.InvalidDevices ? colors.Bad : blockReason != null || draft.Dirty ? colors.Warm : colors.Muted);
    }
}


