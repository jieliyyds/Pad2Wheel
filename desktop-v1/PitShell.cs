using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Shapes;

namespace G7Pro;

// Uniform horizontal grid, elastic vertical tracks. Always measured against the same
// client rectangle, independent of the selected page or previous DPI.
internal sealed class PitViewport : Decorator
{
    private readonly Viewbox fit = new() { Stretch = Stretch.Uniform };
    private double extra = -1;
    private Canvas page;
    private Action<double> resize;
    internal PitViewport() { Child = fit; ClipToBounds = true; }

    internal void Present(Canvas next, Action<double> layout)
    {
        page = next;
        resize = layout;
        extra = -1;
        fit.Child = next;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size size)
    {
        if (page == null || !double.IsFinite(size.Width + size.Height) || size.Width < 1)
            return base.MeasureOverride(size);
        double stretch = PitMetrics.Extra(size.Width, size.Height);
        if (Math.Abs(stretch - extra) > .001)
        {
            extra = stretch;
            page.Height = 824 + stretch;
            resize?.Invoke(stretch);
        }
        fit.Measure(size);
        return size;
    }
}

internal sealed partial class MainWindow
{
    private static readonly ResourceDictionary Templates = new()
    {
        Source = new Uri("pack://application:,,,/Pad2Wheel;component/PitControls.xaml", UriKind.Absolute)
    };
    private Action<double> reflow;
    private void StretchPanel(Canvas c, double factor = 1)
    {
        var box = (CutPanel)c.Parent;
        double height = box.Height;
        reflow += extra => box.Height = height + extra * factor;
    }
    private void AnchorY(FrameworkElement element, double factor = 1)
    {
        double top = Canvas.GetTop(element);
        reflow += extra => Canvas.SetTop(element, top + extra * factor);
    }
    private void Lower(Canvas c, double top, double factor = 1)
    {
        foreach (FrameworkElement element in c.Children)
            if (Canvas.GetTop(element) >= top) AnchorY(element, factor);
    }
    private void Grow(FrameworkElement element, double factor = 1)
    {
        double height = element.Height;
        reflow += extra => element.Height = height + extra * factor;
    }
    private static void AttachStyles(FrameworkElement node, Colorset palette)
    {
        var scroll = new Style(typeof(ScrollBar));
        scroll.Setters.Add(new Setter(Control.TemplateProperty, RailTemplate));
        scroll.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        scroll.Setters.Add(new Setter(ForegroundProperty, palette.Muted));
        var vertical = new Trigger { Property = ScrollBar.OrientationProperty, Value = Orientation.Vertical };
        vertical.Setters.Add(new Setter(WidthProperty, 12d));
        scroll.Triggers.Add(vertical);
        var horizontal = new Trigger { Property = ScrollBar.OrientationProperty, Value = Orientation.Horizontal };
        horizontal.Setters.Add(new Setter(HeightProperty, 12d));
        scroll.Triggers.Add(horizontal);
        scroll.Triggers.Add(new Trigger
        {
            Property = IsMouseOverProperty, Value = true,
            Setters = { new Setter(ForegroundProperty, palette.Accent) }
        });
        node.Resources[typeof(ScrollBar)] = scroll;
        node.Resources["PitAccent"] = palette.Accent;
        node.Resources["PitSurface"] = palette.Panel;
        var check = new Style(typeof(CheckBox));
        check.Setters.Add(new Setter(Control.TemplateProperty, ChecklistFrame));
        check.Setters.Add(new Setter(BackgroundProperty, palette.Recess));
        check.Setters.Add(new Setter(BorderBrushProperty, palette.Muted));
        node.Resources[typeof(CheckBox)] = check;
        // The default Windows ScrollViewer applies a theme style to its internal
        // bars. Provide our own template so theme-specific styles cannot leak in.
        var viewer = new Style(typeof(ScrollViewer));
        viewer.Setters.Add(new Setter(Control.TemplateProperty, ViewerTemplate));
        node.Resources[typeof(ScrollViewer)] = viewer;
    }

    private static ControlTemplate ViewerTemplate => (ControlTemplate)Templates[nameof(ViewerTemplate)];
    private static ControlTemplate RailTemplate => (ControlTemplate)Templates[nameof(RailTemplate)];

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int key, ref int value, int bytes);

    private static void ApplyFrame(Window window, bool light)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int corner = window.WindowState == WindowState.Maximized ? 1 : 2;
        int dark = light ? 0 : 1;
        _ = DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    private static readonly string[] tabKeys = ["home","devices","games","settings"];
    private readonly Dictionary<string, (Button tab, Border line)> navItems = [];
    private Button maximize;
    private TextBlock brand;
    private Border headerStatusPlate,headerStatusGlow;
    private string lastHeaderVisualState,selectedTab;
    private bool CanAnimateCockpit()=>CockpitPolish.MotionAllowed(IsVisible&&IsActive&&WindowState!=WindowState.Minimized,verifying);
    private void ClearCockpitPulses()
    {
        CockpitPolish.Pulse(headerStatusGlow,false);
        CockpitPolish.Pulse(homeStatusGlow,false);
        foreach(var visual in pitRoleVisuals.Values)CockpitPolish.Pulse(visual.glow,false);
        foreach(var item in navItems.Values)CockpitPolish.SelectMark(item.line,false,false,false);
        CockpitPolish.Pulse(draftReceiptGlow,false);
    }
    private void RefreshCockpitHeader(string state,Brush color,bool freshSignal)
    {
        if(headerStatusPlate is null||state==lastHeaderVisualState)return;
        bool changed=lastHeaderVisualState!=null;
        lastHeaderVisualState=state;
        headerStatusPlate.Background=SystemParameters.HighContrast ? colors.Recess : CockpitPolish.Tint(color,15);
        headerStatusPlate.BorderBrush=SystemParameters.HighContrast ? color : CockpitPolish.Tint(color,49);
        headerStatusGlow.Background=CockpitPolish.Tint(color,35);
        headerStatusGlow.BorderBrush=CockpitPolish.Tint(color,135);
        CockpitPolish.Pulse(headerStatusGlow,changed && freshSignal && CanAnimateCockpit(),440,.6);
    }
    private StackPanel identity;
    private void SyncChrome()
    {
        var next=page is "game-setup" || store.Games.Any(g=>g.Id==page) ? "games" : page;
        // A static initial selection; only a navigation the user can see earns a short sweep.
        bool switching=selectedTab!=null && selectedTab!=next;
        bool fromRight=Array.IndexOf(tabKeys,next) < Array.IndexOf(tabKeys,selectedTab);
        foreach (var (key, value) in navItems)
        {
            bool active=key==next;
            value.tab.Foreground=active ? colors.Ink : colors.Muted;
            value.line.Background=active ? colors.Accent : Brushes.Transparent;
            if (selectedTab!=next)
                CockpitPolish.SelectMark(value.line,active,switching && CanAnimateCockpit(),fromRight);
            if (key == "devices") value.tab.Content = draft?.Dirty == true ? "设备与通道 ·" : "设备与通道";
        }
        selectedTab=next;
        if (maximize == null) return;
        bool restore = WindowState == WindowState.Maximized;
        maximize.Content = CaptionIcon(restore ? "M3 6H13V16H3Z M6 4V2H17V13H15" : "M2 2H16V16H2Z", 14);
        AutomationProperties.SetName(maximize, restore ? "还原" : "最大化");
        maximize.ToolTip = restore ? "还原" : "最大化";
        ApplyFrame(this, colors.Light);
    }
    private static Path CaptionIcon(string geometry, int size)
    {
        var icon = new Path
        {
            Data = Geometry.Parse(geometry),
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
        icon.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        return icon;
    }
    private void HeaderWidth(double width)
    {
        if (brand == null) return;
        brand.Text = width < 1110 ? "P2W" : "PAD2WHEEL";
        // Balance the 368-DIP control rail when there is room; compress the
        // reserved drag area before shrinking the four navigation targets.
        identity.Width = PitMetrics.BrandWidth(width);
        foreach (var item in navItems.Values) { item.tab.Width = width < 1110 ? 124 : 146; item.tab.FontSize = width < 1110 ? 15 : 17; }
    }
    private Border Header()
    {
        navItems.Clear();
        selectedTab=null;
        var header = new DockPanel { Background = CockpitPolish.Finish(colors.Panel) };
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(controls, Dock.Right);
        header.Children.Add(controls);
        outputState = Text("", 13, colors.Muted);
        outputState.VerticalAlignment = VerticalAlignment.Center;
        outputState.TextWrapping = TextWrapping.NoWrap;
        outputState.Width = 160;
        var statusHost=new Grid{Width=160,Height=36,VerticalAlignment=VerticalAlignment.Center};
        headerStatusPlate=new Border{CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(1),Background=colors.Recess,BorderBrush=colors.Edge,Margin=new Thickness(0,1,3,1),IsHitTestVisible=false};
        headerStatusGlow=new Border{CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(1),Opacity=0,Margin=new Thickness(0,1,3,1),IsHitTestVisible=false};
        outputState.TextAlignment=TextAlignment.Center;
        statusHost.Children.Add(headerStatusPlate);statusHost.Children.Add(headerStatusGlow);statusHost.Children.Add(outputState);
        controls.Children.Add(statusHost);
        lastHeaderVisualState=null;
        Button Caption(string key, string text, string geometry, Action click, bool theme = false)
        {
            var button = Action(text, click, chrome: true, tip: text);
            Identify(button, key);
            button.Content = CaptionIcon(geometry, theme ? 19 : 14);
            button.ContentTemplate = null;
            button.Width = theme ? 43 : 50;
            button.Height = theme ? 40 : 50;
            button.Margin = theme ? new Thickness(2, 0, 13, 0) : new Thickness(0);
            button.Foreground = colors.Ink;
            button.BorderBrush = theme ? colors.Edge : Brushes.Transparent;
            button.Background = theme ? colors.Recess : Brushes.Transparent;
            button.MouseEnter += (_, _) => { button.Background = key == "close" ? Colorset.Brush("#C42B35") : colors.Edge; button.Foreground = key == "close" ? Brushes.White : colors.Ink; };
            button.MouseLeave += (_, _) => { button.Background = theme ? colors.Recess : Brushes.Transparent; button.Foreground = colors.Ink; };
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            controls.Children.Add(button);
            return button;
        }
        Caption("theme", "外观  /  " + colors.Palette.Label,
            "M7 3C8 7 14 7 15 3L21 6L19 11L16.5 10V20H5.5V10L3 11L1 6Z", ChooseAppearance, true);
        Caption("minimize", "最小化", "M2 10H16", () => WindowState = WindowState.Minimized);
        maximize = Caption("maximize", "最大化", "M2 2H16V16H2Z", ToggleSize);
        Caption("close", "安全退出", "M2 2L16 16 M2 16L16 2", Close);

        var branding = identity = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(23, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        branding.Children.Add(new PathIcon(colors.Accent, "M0 15L9 2H16L7 15Z M10 15L19 2H26L17 15Z M20 15L29 2H36L27 15Z")
        { Width = 34, Height = 16, Margin = new Thickness(0, 0, 10, 0) });
        brand = Text("PAD2WHEEL", 23, digits: true, strong: true);
        brand.FontStyle = FontStyles.Italic;
        brand.TextWrapping = TextWrapping.NoWrap;
        branding.Children.Add(brand);
        DockPanel.SetDock(branding, Dock.Left);
        header.Children.Add(branding);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (caption, key) in new[] { ("通用体感底座", "home"), ("设备与通道", "devices"), ("游戏配置", "games"), ("全局设置与安全", "settings") })
        {
            var tab = Action(caption, () =>
            {
                var id = key;
                if(id=="games")OpenGamePage();
                else if (page != id) Navigate(id);
            }, chrome: true);
            Identify(tab, "nav-" + key);
            tab.Height = 56;
            var line = new Border { Child = tab, BorderThickness = new Thickness(0, 3, 0, 3), BorderBrush = Brushes.Transparent };
            var cell = new Grid();
            cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
            cell.Children.Add(line);
            var indicator = new Border { RenderTransform = new ScaleTransform(1,1), IsHitTestVisible=false };
            Grid.SetRow(indicator,1);
            cell.Children.Add(indicator);
            navItems.Add(key, (tab, indicator));
            tabs.Children.Add(cell);
        }
        navigation = new Border { HorizontalAlignment = HorizontalAlignment.Center, Child = new Viewbox { Child = tabs, StretchDirection = StretchDirection.DownOnly } };
        WindowChrome.SetIsHitTestVisibleInChrome(navigation, true);
        header.Children.Add(navigation);
        HeaderWidth(ActualWidth > 0 ? ActualWidth : Width);
        return new Border { BorderBrush = colors.Edge, BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
    }

    private void Present()
    {
        if (shell == null)
        {
            shell = new Grid { ClipToBounds = true, SnapsToDevicePixels = true };
            shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
            shell.RowDefinitions.Add(new RowDefinition());
            workspace = new PitViewport();
            Grid.SetRow(workspace, 1);
            shell.Children.Add(workspace);
            Content = shell;
            shell.SizeChanged += (_, e) => HeaderWidth(e.NewSize.Width);
        }
        if (titleBar == null || !Equals(titleBar.Tag, colors.Palette))
        {
            if (titleBar != null) shell.Children.Remove(titleBar);
            AttachStyles(this, colors);
            shell.Background = colors.Canvas;
            titleBar = Header();
            titleBar.Tag = colors.Palette;
            shell.Children.Add(titleBar);
        }
        SyncChrome();
        workspace.Present(canvas, reflow);
    }
    private static ControlTemplate AdjustTemplate => (ControlTemplate)Templates[nameof(AdjustTemplate)];
}
