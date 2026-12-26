using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private readonly CancellationTokenSource updateLifetime=new();
    private bool updateLaunchScheduled,updateCheckStarted,updatesClosed;
    private UpdateResult queuedUpdate;
    private Border updateNotice;
    private TextBlock updateNoticeFooter;
    private DispatcherTimer updateNoticeWatch;
    private readonly HashSet<string> offeredUpdates=new(StringComparer.OrdinalIgnoreCase);
    private PitPalette updateNoticePalette;

    private async Task CheckUpdatesAfterLaunch()
    {
        if(updatesClosed||updateLaunchScheduled)return;
        updateLaunchScheduled=true;
        try
        {
            // Let the window and first-run guide paint first. The HTTP check
            // has its own bounded timeout and is never on the input path.
            await Task.Delay(verifying?1:1600,updateLifetime.Token);
        }
        catch(OperationCanceledException){return;}
        if(!updatesClosed&&!updateCheckStarted)await CheckUpdates(automatic:true);
    }

    private bool NoticeEligible() =>
        !updatesClosed && shell?.IsLoaded==true && IsVisible&&IsActive&&IsEnabled&&
        !OwnedWindows.OfType<Window>().Any(w=>w.IsVisible)&&
        WindowState!=WindowState.Minimized&&page=="home"&&!detailsOpen&&!pairingOpen&&!homeConnectOpen&&
        !closing&&!DraftTransition&&!engine.Busy&&draft?.Dirty!=true&&
        Snapshot is not {Running:true}&&Snapshot is not {Live:true}&&
        shell.ActualWidth>=520&&workspace?.ActualHeight-UpdateNoticeTop()>=296;

    private void QueueUpdateNotice(UpdateResult candidate)
    {
        if(updatesClosed||!UpdateCheck.IsTrustedReleaseLink(candidate)||offeredUpdates.Contains(candidate.Version))return;
        if(queuedUpdate?.Version==candidate.Version)return;
        HideUpdateNotice();
        queuedUpdate=candidate;
        // A slow/blocked request, first-run guide, or driving session never
        // gets a modal or focus change. Only the pending/visible notification
        // owns this short-lived watchdog, not the UI or input frame timer.
        updateNoticeWatch??=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(650)};
        updateNoticeWatch.Tick-=UpdateNoticeTick;
        updateNoticeWatch.Tick+=UpdateNoticeTick;
        updateNoticeWatch.Start();
        RefreshUpdateNotice();
    }

    private void UpdateNoticeTick(object sender,EventArgs args)=>RefreshUpdateNotice();

    private void RefreshUpdateNotice()
    {
        if(updatesClosed)return;
        if(updateNotice!=null)
        {
            if(!NoticeEligible()||!Equals(updateNoticePalette,colors.Palette))
            {HideUpdateNotice();return;}
            PositionUpdateNotice(updateNotice);
            return;
        }
        if(queuedUpdate==null||!NoticeEligible())return;
        var candidate=queuedUpdate;
        queuedUpdate=null;
        if(!offeredUpdates.Add(candidate.Version)){StopUpdateNoticeWatch();return;}
        ShowUpdateNotice(candidate);
    }

    private double UpdateNoticeTop()
    {
        if(workspace==null)return 82;
        double top=82;
        // Anchor below the actual scaled top-row connection/guide controls
        // rather than overlapping them on DPI or 4K displays.
        if(canvas?.IsLoaded==true&&workspace.IsLoaded)
        {
            try
            {
                double y=canvas.TranslatePoint(new Point(0,96),workspace).Y;
                if(double.IsFinite(y))top=Math.Max(12,y+10);
            }
            catch(InvalidOperationException){}
        }
        return top;
    }

    private void PositionUpdateNotice(Border card)
    {
        if(shell==null||workspace==null)return;
        card.Width=Math.Clamp(shell.ActualWidth*.40,300,380);
        card.Margin=new Thickness(12,UpdateNoticeTop(),22,12);
    }

    private void ShowUpdateNotice(UpdateResult candidate)
    {
        var card=new Border
        {
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,
            BorderThickness=new Thickness(1),BorderBrush=colors.Edge,CornerRadius=new CornerRadius(11),
            Background=CockpitPolish.Finish(colors.Panel),Padding=new Thickness(15,11,15,13),
            SnapsToDevicePixels=true,UseLayoutRounding=true
        };
        Identify(card,"update-notice");
        AutomationProperties.SetName(card,"发现正式版更新 "+candidate.Version);
        var content=new StackPanel();
        var header=new DockPanel{LastChildFill=true};
        var close=Action("×",HideUpdateNotice,chrome:true,tip:"关闭，本次不再弹出");
        close.Width=29;close.Height=28;DockPanel.SetDock(close,Dock.Right);Identify(close,"update-notice-close");
        header.Children.Add(close);

        var mark=new Border
        {
            Width=30,Height=30,CornerRadius=new CornerRadius(8),
            BorderBrush=colors.Good,BorderThickness=new Thickness(1),
            Background=CockpitPolish.Tint(colors.Good,19),Margin=new Thickness(0,0,9,0),
            Child=LineIcon("M12 20V3 M6 9L12 3L18 9 M4 17V22H20V17",colors.Good)
        };
        DockPanel.SetDock(mark,Dock.Left);header.Children.Add(mark);
        var title=Text("发现正式版更新",16,strong:true);
        title.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(title,AutomationLiveSetting.Polite);
        AutomationProperties.SetName(title,"发现正式版更新 "+candidate.Version);
        header.Children.Add(title);
        content.Children.Add(header);

        var version=Text("当前 "+UpdateCheck.InstalledVersion+"  →  "+candidate.Version,18,colors.Ink,strong:true);
        version.Margin=new Thickness(0,9,0,6);
        version.MaxHeight=45;version.ToolTip=version.Text;
        Identify(version,"update-notice-version");
        content.Children.Add(version);
        var divider=new Border {Height=1,Background=colors.Edge,Margin=new Thickness(0,1,0,9),IsHitTestVisible=false};
        content.Children.Add(divider);
        var summary=Text(candidate.Summary??"发布说明将在正式发布页显示。",13.5,colors.Muted);
        summary.MaxHeight=54;
        summary.ToolTip=summary.Text;
        Identify(summary,"update-notice-summary");
        content.Children.Add(summary);
        updateNoticeFooter=Text(candidate.Source==UpdateSource.Website?
            "打开 Pad2Wheel 官网；不会自动下载、安装。":
            "打开 GitHub 官方发布页；不会自动下载、安装。",12,colors.Muted);
        updateNoticeFooter.Margin=new Thickness(0,9,0,0);
        updateNoticeFooter.MaxHeight=36;
        content.Children.Add(updateNoticeFooter);

        var actions=new Grid{Margin=new Thickness(0,11,0,0)};
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(10)});
        actions.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.55,GridUnitType.Star)});
        var later=Action("稍后",HideUpdateNotice,tip:"本次不再弹出，可在全局设置中查看");
        later.Height=35;Identify(later,"update-notice-later");
        actions.Children.Add(later);
        var open=Action(candidate.Source==UpdateSource.Website?"前往官网  ↗":"前往下载  ↗",()=>
        {
            // Only explicit user action opens the fixed official site, or
            // the exact trusted GitHub release on the fallback path.
            if(!UpdateCheck.IsTrustedReleaseLink(candidate))return;
            if(OpenProjectLink(candidate.ReleasePage))HideUpdateNotice();
            else if(updateNoticeFooter!=null)
            {updateNoticeFooter.Text="未能打开浏览器。请稍后在设置中重试。";updateNoticeFooter.Foreground=colors.Warm;}
        },true,tip:candidate.Source==UpdateSource.Website?"在浏览器中打开 Pad2Wheel 官网":"在浏览器中打开 GitHub 官方正式版发布页");
        open.Height=35;Grid.SetColumn(open,2);Identify(open,"update-notice-open");actions.Children.Add(open);
        content.Children.Add(actions);
        card.Child=content;
        Grid.SetRow(card,1);System.Windows.Controls.Panel.SetZIndex(card,30);
        updateNotice=card;updateNoticePalette=colors.Palette;
        PositionUpdateNotice(card);
        shell.Children.Add(card);
        CockpitPolish.Enter(card,CanAnimateCockpit());
        // No ShowDialog, Topmost, activation, focus or transparent hit-test
        // layer. Only the small card itself occupies the corner.
        _=Dispatcher.InvokeAsync(()=>
        {
            if(ReferenceEquals(updateNotice,card))
                System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(title)
                    ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        },DispatcherPriority.Loaded);
    }

    private void StopUpdateNoticeWatch()
    {
        if(updateNoticeWatch==null)return;
        updateNoticeWatch.Stop();
        updateNoticeWatch.Tick-=UpdateNoticeTick;
        updateNoticeWatch=null;
    }

    private void HideUpdateNotice()
    {
        if(updateNotice!=null)
        {
            CockpitPolish.CancelEntrance(updateNotice);
            shell?.Children.Remove(updateNotice);
            updateNotice=null;updateNoticeFooter=null;updateNoticePalette=null;
        }
        if(queuedUpdate==null)StopUpdateNoticeWatch();
    }

    private void CancelQueuedUpdate()
    {
        queuedUpdate=null;
        HideUpdateNotice();
    }

    private void CloseUpdateUi()
    {
        if(updatesClosed)return;
        updatesClosed=true;
        updateLifetime.Cancel();
        updateLifetime.Dispose();
        CancelQueuedUpdate();
    }
}
