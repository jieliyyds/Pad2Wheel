// Deliberately separate verification binary. Never inject input from the shipped app.
// Run only on an isolated, unlocked Windows test desktop. A foreground change fails
// the test instead of clicking an unrelated application. No device or driver access.
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class PitDesktop
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static Assembly assembly;
    static Type TypeOf(string name) => assembly.GetType("G7Pro." + name, true);
    static object Make(string name, params object[] args) => Activator.CreateInstance(TypeOf(name), All, null, args, null);
    static object Get(object obj, string name) => obj.GetType().GetProperty(name, All).GetValue(obj);
    static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, All).Invoke(obj, args);
    static void Require(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
    static Window win;
    static string folder;
    [StructLayout(LayoutKind.Sequential)] struct XY { internal int X, Y; }
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] internal uint Type;
        [FieldOffset(8)] internal ushort Key;
        [FieldOffset(12)] internal uint KeyFlags;
        [FieldOffset(16)] internal int MouseData;
        [FieldOffset(20)] internal uint MouseFlags;
    }
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint WindowFromPoint(XY p);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] data, int size);
    static nint Hwnd(Window root) => new WindowInteropHelper(root).Handle;
    static void Foreground(Window root) => Require(root.IsActive && GetForegroundWindow() == Hwnd(root), "test desktop not foreground");
    static void Send(params Input[] input) => Require(SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) == input.Length, "SendInput failed");
    static async Task Settle()
    {
        await Task.Delay(90);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }
    static void Shot(string name)
    {
        var root = (FrameworkElement)win.Content;
        var dpi = VisualTreeHelper.GetDpi(win);
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(output);
        Console.WriteLine($"{name}: {image.PixelWidth} × {image.PixelHeight}, {dpi.PixelsPerInchX} dpi");
    }
    static FrameworkElement Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement f && AutomationProperties.GetAutomationId(f) == id) return f;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find(VisualTreeHelper.GetChild(root, i), id) is { } child) return child;
        return null;
    }
    static FrameworkElement Locate(string id, Window root = null)
    {
        var target = Find(root ?? win, id);
        Require(target is { IsEnabled: true, IsVisible: true } && target.ActualWidth > 1 && target.ActualHeight > 1, "inaccessible: " + id);
        return target;
    }
    static Point Center(string id, Window owner = null)
    {
        var target = Locate(id, owner);
        return target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
    }
    static void Move(Point to, Window root)
    {
        Foreground(root);
        var point = new XY { X = (int)Math.Round(to.X), Y = (int)Math.Round(to.Y) };
        Require(WindowFromPoint(point) == Hwnd(root), "point off app: " + to);
        Require(SetCursorPos(point.X, point.Y), "cursor not available");
    }
    static async Task Click(string id, Window owner = null)
    {
        owner ??= win;
        Move(Center(id, owner), owner);
        await Task.Delay(35);
        Foreground(owner);
        Send(new Input { MouseFlags = 2 }, new Input { MouseFlags = 4 });
        await Settle();
    }
    static async Task Key(ushort key, Window owner = null)
    {
        Foreground(owner ?? win);
        Send(new Input { Type = 1, Key = key }, new Input { Type = 1, Key = key, KeyFlags = 2 });
        await Settle();
    }
    static async Task Drag(string id, string target, bool escape = false)
    {
        await Task.Delay((int)GetDoubleClickTime() + 40);
        var start = Center(id);
        var end = Center(target);
        Move(start, win); await Task.Delay(60);
        Foreground(win);
        Send(new Input { MouseFlags = 2 });
        try
        {
            await Task.Delay(80);
            for (int i = 1; i <= 12; i++)
            {
                Move(start + (end - start) * (i / 12d), win);
                await Task.Delay(24);
                if (i == 6)
                {
                    Require(((Canvas)Locate("cable-preview")).Children.Count == 1, "no live drag line");
                    Shot("drag-" + target + (escape ? "-escape" : ""));
                }
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var trace = ((Canvas)Locate("cable-preview")).Children.OfType<System.Windows.Shapes.Path>().Single();
            bool blocked = id == "port-@Phone" && target == "target-Pedals-1";
            Require(Equals(trace.Tag, blocked ? "blocked" : "snap"), "drop feedback did not match actual target");
            Require(trace.Data is GeometryGroup shape && shape.Children.Count == (blocked ? 3 : 2), "missing tip or denial mark");
            Shot("hover-" + target + (blocked ? "-blocked" : "-snap"));
            if (escape) await Key(0x1b);
        }
        finally { Send(new Input { MouseFlags = 4 }); }
        await Settle();
        Require(((Canvas)Locate("cable-preview")).Children.Count == 0, "stuck drag");
    }
    static async Task Run()
    {
        string scratch = Path.Combine(folder, "sandbox");
        var profiles = Make("Profiles", scratch);
        var empty = TypeOf("DeviceMap").GetField("Empty", All).GetValue(null);
        object Add(object map, string key) => Call(map, "Add", Enum.Parse(TypeOf("Source"), key));
        Call(profiles, "SaveDevices", Add(Add(Add(empty, "Phone"), "Pad"), "G7"));
        string file = Path.Combine(scratch, "devices.json");
        byte[] before = File.ReadAllBytes(file);
        win = (Window)Make("MainWindow", profiles, true);
        win.Width = Math.Min(1280, SystemParameters.WorkArea.Width);
        win.Height = Math.Min(800, SystemParameters.WorkArea.Height);
        win.Show();
        win.Activate();
        await Settle();
        var shell = win.Content;
        var header = Locate("nav-home");
        Shot("01-home");
        await Click("maximize"); await Task.Delay(500);
        Require(win.WindowState == WindowState.Maximized, "maximize");
        Shot("02-max");
        await Click("maximize"); await Task.Delay(500);
        Require(win.WindowState == WindowState.Normal, "restore");
        foreach (var tab in new[] { "games", "settings", "devices" })
        {
            await Click("nav-" + tab);
            Require(ReferenceEquals(shell, win.Content) && ReferenceEquals(header, Locate("nav-home")), "shell rebuilt");
            Shot("03-" + tab);
            if (tab == "games")
            {
                var guide = (ScrollViewer)Locate("game-guide");
                Move(Center("game-guide"), win);
                await Task.Delay(75);
                Foreground(win);
                Send(new Input { MouseFlags = 0x0800, MouseData = -120 });
                await Settle();
                Require(guide.ScrollableHeight > 0 && guide.VerticalOffset > 0, "wheel did not scroll the binding guide");
                Shot("03b-game-scroll");
            }
        }
        await Click("graph");
        Locate("controller-capability-group");
        Require(Center("port-@G7").Y < Center("port-@Pad").Y, "group keeps distinct native endpoints visible");
        string Route(string key = "Steering") => Get(Get(win, "Work"), key).ToString();
        void Unchanged() => Require(before.SequenceEqual(File.ReadAllBytes(file)), "wrote pending draft before confirmation");
        const string phone = "port-@Phone", turn = "target-Steering-0";
        await Click(phone);
        Require(Route() == "None", "press committed a connection");
        await Key(0x1b);
        await Drag(phone, turn, true);
        Require(Route() == "None", "Esc changed assignment");
        await Drag(phone, "target-Pedals-1");
        Require(Route() == "None" && Route("Pedals") == "None", "mismatched role");
        await Drag(phone, turn);
        Require(Route() == "Phone", "phone steering");
        await Click("undo"); Require(Route() == "None", "undo");
        await Click("roles"); await Click("redo"); Require(Route() == "Phone", "redo across views");
        await Click("graph");
        Window Review() => win.OwnedWindows.OfType<Window>().Single(x => x.IsVisible);
        await Drag("port-@G7", turn);
        await Click("cancel-replace", Review());
        Require(Route() == "Phone", "cancel replacement");
        await Drag("port-@G7", turn);
        await Click("confirm-replace", Review());
        Require(Route() == "G7", "explicit replacement");
        await Click("undo"); Require(Route() == "Phone", "undo replacement");
        await Click(turn);
        var inspectorLocation = Center(turn);
        await Click("unlink-Steering-0"); Require(Route() == "None", "visible unlink");
        Require((Center(turn) - inspectorLocation).Length < 2, "unlink shifted graph under cursor");
        Require(Find(win, "save") is Button { IsEnabled: false }, "restoring the original mapping still shows unsaved changes");
        await Click("undo"); Require(Route() == "Phone", "undo unlink");
        Require((Center(turn) - inspectorLocation).Length < 2, "undo collapsed inspector");
        await Key(0x1b);
        await Drag(phone, "target-Dashboard-0");
        await Drag("port-@Pad", "target-Pedals-1");
        await Drag("port-@Pad", "target-Buttons-0");
        Require(Route("Dashboard") == "Phone" && Route("Pedals") == "Pad" && Route("Buttons") == "Pad", "fan-out");
        Shot("04-graph");
        await Click("nav-home"); await Click("nav-devices");
        Require(Route() == "Phone" && Route("Buttons") == "Pad", "lost pending draft");
        await Click("theme");
        await Click("theme-mono-light", Review());
        var settings = Get(Make("Profiles", scratch), "Settings");
        Require((bool)Get(settings, "Light") && Get(settings, "Livery").ToString() == "mono", "shirt selection did not persist");
        Require(Route() == "Phone" && Route("Buttons") == "Pad", "theme discarded draft");
        await Click("undo"); Require(Route("Buttons") == "None", "theme discarded undo history");
        await Click("redo"); Require(Route("Buttons") == "Pad", "theme discarded redo history");
        Shot("05-light");
        await Click("nav-home"); Shot("06-light-wheel");
        await Click("nav-settings");
        await Click("theme-classic-dark");
        settings = Get(Make("Profiles", scratch), "Settings");
        Require(!(bool)Get(settings, "Light") && Get(settings, "Livery").ToString() == "classic", "settings selection");
        Shot("06b-classic");
        await Click("effect-settings");
        var preview = Review();
        foreach (var id in new[] { "pulse", "road", "wind", "rain" })
            Require(Find(preview, "effect-" + id) == null, "retired style still in WPF choices");
        bool Playing(string id) => AutomationProperties.GetItemStatus(Locate("effect-" + id, preview)) == "模拟预览播放中";
        if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
        {
            Move(Center("effect-warp", preview), preview); await Settle();
            Require(Playing("warp") && !Playing("classic"), "exactly one effect thumbnail after real hover");
            Move(Center("effect-classic", preview), preview); await Settle();
            Require(!Playing("warp") && Playing("classic"), "switch preview on real pointer move");
            Move(Center("effect-cancel", preview), preview); await Settle();
            Require(!Playing("classic"), "pointer exit stops thumbnail");
            await Key(0x09, preview); await Key(0x09, preview); await Key(0x09, preview);
            Require(Playing("classic"), "real keyboard focus previews the first tile");
        }
        await Click("effect-warp", preview);
        await Click("effect-cancel", Review());
        string Effect() => Get(Get(Make("Profiles", scratch), "Settings"), "Effect").ToString();
        Require(Effect() == "classic", "cancel saved an appearance preview");
        await Click("effect-settings");
        await Click("effect-warp", Review());
        await Click("effect-apply", Review());
        Require(Effect() == "warp", "desktop effect not saved");
        Unchanged();
        await Click("nav-home"); Shot("06c-effect");
        await Click("nav-settings");
        await Click("theme");
        await Click("theme-apex-dark", Review());
        Require(Get(Get(Make("Profiles", scratch), "Settings"), "Livery").ToString() == "apex", "return to red");
        await Click("nav-devices");
        Unchanged();
        await Click("save");
        var dialog = win.OwnedWindows.OfType<Window>().Single(x => x.IsVisible);
        Unchanged();
        await Click("back-review", dialog);
        Unchanged();
        await Click("save");
        dialog = win.OwnedWindows.OfType<Window>().Single(x => x.IsVisible);
        await Click("confirm-save", dialog);
        Require(!before.SequenceEqual(File.ReadAllBytes(file)) &&
            Get(Get(Make("Profiles", scratch), "Devices"), "Steering").ToString() == "Phone", "persisted selection");
        Shot("07-committed");
        var savedMap = Get(profiles, "Devices");
        var dashboardOnly = Call(savedMap, "Assign", Enum.Parse(TypeOf("Role"), "Steering"), Enum.Parse(TypeOf("Source"), "G7"));
        Call(profiles, "SaveDevices", dashboardOnly);
        await Click("nav-home");
        Require(((Button)Locate("home-drive-start")).Content.ToString() == "连接并启动设备", "dashboard-aware start label");
        Require(((Button)Locate("home-dashboard-link")).Content.ToString() == "连接手机仪表" &&
            Center("home-dashboard-link").Y > Center("home-drive-start").Y &&
            Center("home-dashboard-link").X < Center("home-drive-start").X, "dashboard CTA in the lower input panel before engine start");
        await Click("home-dashboard-link");
        Require((bool)win.GetType().GetField("pairingOpen", All).GetValue(win), "start-side CTA opens pairing before hardware starts");
        Shot("08-dashboard-pairing");
        File.WriteAllText(Path.Combine(folder, "PASS.txt"), "Native pointer capture, preview, cancel, mismatched target, fan-out, undo/redo, unlink, switching, apply; no hardware.");
    }
    [STAThread]
    static int Main(string[] args)
    {
        if (args is not ["--isolated-desktop", var output, var expected] || !Environment.UserInteractive ||
            Environment.GetEnvironmentVariable("P2W_ISOLATED_DESKTOP") != "1") return 2;
        folder = Path.Combine(Path.GetFullPath(output), "pointer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        assembly = Assembly.Load("G7Pro");
        Require(File.ReadAllBytes(expected).SequenceEqual(File.ReadAllBytes(assembly.Location)), "not the reviewed desktop assembly");
        Application.ResourceAssembly = assembly;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            int code = 0;
            try { await Run(); }
            catch (Exception e) { Console.Error.WriteLine(e); File.WriteAllText(Path.Combine(folder, "FAILED.txt"), e.ToString()); code = 1; }
            finally { win?.Close(); app.Shutdown(code); }
        };
        return app.Run();
    }
}
