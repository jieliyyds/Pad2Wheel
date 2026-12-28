using System.IO;
using System.Windows;

namespace G7Pro;

internal static class Program
{
    internal static NormalInstance Instance { get; private set; }
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application();
        // Separate, read-only walkthrough; no real user profile, hotkey, pairing or driving.
        if(args is ["--verify-retired-input-guard",var mappedResults])return Verification.VerifyKp40MappedUi(mappedResults);
        if (args is ["--verify-g7-1004-ui",var g7UiResults]) return Verification.Verify1004Ui(g7UiResults);
        if (args is ["--verify-fh4-platforms",var platformResults]) return Verification.VerifyFh4Platforms(platformResults);
        if (args is ["--verify-game-profile-share",var shareResults]) return Verification.VerifyGameProfileShareUi(shareResults);
        if (args is ["--verify-game-catalog-ui",var catalogResults]) return Verification.VerifyGameCatalogUi(catalogResults);
        if (args is ["--verify-8k-probe",var probeResults]) return G7EightKProbe.Verify(probeResults);
        if (args is ["--verify-g7-input",var g7Results]) return Verification.VerifyG7Input(g7Results);
        if (args is ["--verify-ascii-shortcut-fixture",var asciiResults]) return Verification.RunAsciiShortcutFixture(asciiResults);
        if (args is ["--verify-input-report",var inputResults]) return Verification.VerifyInputReport(inputResults);
#if P2W_HOME_CONNECTION_VERIFY
        if (args is ["--verify-home-connections", var homeResults]) return HomeConnectionDesktopTests.Run(homeResults);
        if (args is ["--verify-routing-save", var routingResults]) return RoutingSaveDesktopTests.Run(routingResults);
        if (args is ["--verify-mixed-home", var mixedResults]) return MixedHomeDesktopTests.Run(mixedResults);
        if (args is ["--verify-single-instance", var instanceResults, var copied]) return InstanceDesktopTests.Run(instanceResults,copied);
        if (args.Length >= 3 && args[0] == "--verify-instance-child") return InstanceDesktopTests.Child(args[1..]);
#endif
        if (args is ["--verify-guide",var guideResults]) return GuideTests.Run(guideResults);
        if (args is ["--try-first-run"])
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var scratch = Path.Combine(Path.GetTempPath(), "Pad2Wheel-guide-" + Guid.NewGuid().ToString("N"));
            try
            {
                var preview = new MainWindow(new Profiles(scratch), forVerification:true);
                ShowGuideOnFirstRender(preview, () => { preview.Close(); app.Shutdown(); });
                return app.Run(preview);
            }
            finally
            {
                // Delete only our known marker and only an empty directory; never recurse.
                try { File.Delete(Path.Combine(scratch,"welcome-guide.seen")); File.Delete(Path.Combine(scratch,"game-defaults-v2")); Directory.Delete(scratch); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        if (args is ["--pit-preview",var dest]) return Verification.PitPreview(dest);
        if (args is ["--verify", var fullFolder, var forza, var truck]) return Verification.Run(fullFolder, forza, truck);
        if (args is ["--verify", var folder]) return Verification.Run(folder);
        if (args is ["--diagnostics"]) { Diagnostics.SaveFromDialog(); return 0; }
        string transfer = null, selectedReceipt = null;
        if(args is ["--connect-devices", var instanceTicket, var hint] && hint.Length <= 160)
        { args=["--connect-devices",instanceTicket]; selectedReceipt=hint; }
        if (args is [var action,var ticket] && action is "--start" or "--connect-devices")
        { args = [action]; transfer = ticket; }
        bool removal = args is ["--remove"];
        using var lease = removal ? null : new NormalInstance();
        if (!removal)
        {
            if (!lease.Acquire(transfer, ServiceAccess.Admin && transfer != null))
            {
                // For an attempted elevation the original window reports a
                // failed handoff itself; do not leave behind an extra popup.
                if (transfer == null)
                    MessageBox.Show(NormalInstance.AlreadyRunning, "Pad2Wheel",MessageBoxButton.OK,MessageBoxImage.Information);
                return transfer == null ? 0 : 1;
            }
            Instance = lease;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            Diagnostics.Write("desktop unhandled error", eventArgs.ExceptionObject as Exception);
        Diagnostics.Write(args is ["--start"] ? "desktop started after administrator confirmation" : "desktop started");
        app.Exit += (_, _) => Diagnostics.Write("desktop closed normally");
        if (args is ["--remove"])
        {
            if (!ServiceAccess.Admin)
            {
                try { ServiceAccess.RelaunchElevated("--remove"); return 0; }
                catch (Exception error)
                { MessageBox.Show(Engine.Friendly(error), "Pad2Wheel"); return 1; }
            }
            using var lockout = new Mutex(false, @"Global\OpenBot.G7ProWheelM1.Control");
            if (!MainWindow.TryTake(lockout))
            { MessageBox.Show("请先停止正在运行的方向盘程序。", "Pad2Wheel"); return 1; }
            try { MessageBox.Show(ServiceAccess.Run("remove"), "Pad2Wheel"); return 0; }
            catch (Exception error) { MessageBox.Show(Engine.Friendly(error), "Pad2Wheel"); return 1; }
            finally { lockout.ReleaseMutex(); }
        }

        var window = new MainWindow(new Profiles(Diagnostics.Root));
        if (args is ["--start"]) window.Loaded += (_, _) => window.BeginHardware(offerDashboard: true);
        if (args is ["--connect-devices"])
        {
            void ConnectAfterElevation(object sender, EventArgs e)
            {
                window.ContentRendered -= ConnectAfterElevation;
                window.OpenHomeConnections(afterAdmin: true, receipt: selectedReceipt);
            }
            window.ContentRendered += ConnectAfterElevation;
        }
        if (args.Length == 0) ShowGuideOnFirstRender(window);
        return app.Run(window);
    }

    private static void ShowGuideOnFirstRender(MainWindow window, Action finished = null)
    {
        void Rendered(object sender, EventArgs e)
        {
            window.ContentRendered -= Rendered;
            try { window.FirstRun(); }
            finally { finished?.Invoke(); }
        }
        window.ContentRendered += Rendered;
    }
}


