using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private UpdateResult update = new(UpdateState.Idle);
    private (TextBlock Result, Button Check, Button Open) updateControls;
    private (Hyperlink Home, Hyperlink Issues) updateLinks;
    private Uri updatePage;
    private string updateLinkError,updateCooldownNote;
    private long? lastManualUpdateCheck;
    private static readonly TimeSpan ManualUpdateCooldown=TimeSpan.FromSeconds(4);
    private Func<Task<UpdateResult>> verifyUpdateCheck;
    private Action<Uri> verifyProjectLink;

    private void AddUpdates()
    {
        var box = Panel(canvas,42,732,1516,64);
        AnchorY((FrameworkElement)box.Parent);
        Add(box,Text("更新",20,strong:true),23,16,76,35);
        Add(box,Text("当前  " + UpdateCheck.InstalledVersion,15,colors.Ink,digits:true),109,21,301,31);
        var status = Text(update.Text,15,colors.Muted);
        Identify(status,"update-status");
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        Add(box,status,425,21,724,31);
        var check = Action("检查更新",()=>_ = CheckUpdates(),true,tip:"优先检查官网，每次手动检查至少间隔 4 秒");
        AutomationProperties.SetName(check,"检查更新");
        Identify(check,"check-updates");
        Add(box,check,1180,12,137,40);
        var open = Action("查看新版  ↗",()=>{if(UpdateCheck.IsTrustedReleaseLink(update)&&updatePage is not null) OpenProjectLink(updatePage);});
        Identify(open,"open-update-release");
        Add(box,open,1330,12,153,40);
        updateControls = (status,check,open);
        PaintUpdate();

        var footer = new TextBlock { FontSize=13,FontFamily=FontFamily,Foreground=colors.Muted,
            TextAlignment=TextAlignment.Right };
        Hyperlink Link(string name,string id,string address)
        {
            var link = new Hyperlink(new Run(name)) { Foreground=colors.Muted, TextDecorations=null };
            AutomationProperties.SetAutomationId(link,id);
            AutomationProperties.SetName(link,name);
            link.Click += (_,_)=>OpenProjectLink(new Uri(address));
            footer.Inlines.Add(link);
            return link;
        }
        var project = Link("项目官网","project-home",UpdateCheck.Website);
        footer.Inlines.Add(new Run("   ·   "));
        var feedback = Link("反馈问题","project-issues",UpdateCheck.Feedback);
        updateLinks=(project,feedback);
        Add(canvas,footer,1230,800,328,24);
        AnchorY(footer);
    }

    private async Task CheckUpdates(bool automatic=false)
    {
        if (updatesClosed||update.State==UpdateState.Checking||(verifying&&verifyUpdateCheck is null))return;
        if(!automatic)
        {
            if(lastManualUpdateCheck is { } last&&Stopwatch.GetElapsedTime(last)<ManualUpdateCooldown)
            {
                // No timer, loop, or extra HTTP request just to handle rapid
                // clicks. Keep the last result and its trusted link usable.
                updateCooldownNote="两次手动检查请间隔 4 秒";
                PaintUpdate();
                return;
            }
            lastManualUpdateCheck=Stopwatch.GetTimestamp();
        }
        updateCheckStarted=true;
        // An explicit new check supersedes an older postponed notification,
        // even before the replacement HTTP response returns.
        if(!automatic)CancelQueuedUpdate();
        updateLinkError=updateCooldownNote=null;
        update=new(UpdateState.Checking);
        PaintUpdate();
        UpdateResult result;
        try { result=await (verifyUpdateCheck?.Invoke()??UpdateCheck.Run(updateLifetime.Token)); }
        catch { result=new(UpdateState.Unavailable); }
        // A closed window must not be revived by the HTTP continuation.
        if(updatesClosed)return;
        update=result;
        PaintUpdate();
        if(automatic&&update.State==UpdateState.Upgrade)QueueUpdateNotice(update);
        // Manual checking is explicit and always updates the inline result.
        // It supersedes a pending notification, never forces a second toast,
        // and never opens a browser automatically.
        else CancelQueuedUpdate();
    }

    private void PaintUpdate()
    {
        updatePage = UpdateCheck.IsTrustedReleaseLink(update) ? update.ReleasePage : null;
        if (page != "settings" || updateControls.Result is null) return;
        var (status,check,open) = updateControls;
        status.Text = updateLinkError ?? (updateCooldownNote==null?update.Text:update.Text+" · "+updateCooldownNote);
        status.ToolTip=update.State==UpdateState.Upgrade?update.Summary:
            update.Source==UpdateSource.None?null:"版本来源："+update.SourceLabel;
        open.Content=update.Source==UpdateSource.Website?"前往官网  ↗":"查看新版  ↗";
        AutomationProperties.SetName(open,open.Content.ToString());
        status.Foreground = update.State switch
        {
            UpdateState.Upgrade => colors.Good,
            UpdateState.Unavailable => colors.Warm,
            _ => colors.Muted
        };
        check.IsEnabled = update.State != UpdateState.Checking;
        open.Visibility = updatePage is null ? Visibility.Collapsed : Visibility.Visible;
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(status)
            ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private bool OpenProjectLink(Uri url)
    {
        try
        {
            if (verifying) verifyProjectLink?.Invoke(url);
            else Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute=true });
            if(updateLinkError!=null){updateLinkError=null;PaintUpdate();}
            return true;
        }
        catch (Exception failure) when (failure is Win32Exception or InvalidOperationException)
        {
            updateLinkError="未能打开默认浏览器。";
            PaintUpdate();
            return false;
        }
    }
}
