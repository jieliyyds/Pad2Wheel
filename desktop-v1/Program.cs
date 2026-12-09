using System.IO;
using System.Windows;

namespace G7Pro;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application();
        if (args is ["--verify", var fullFolder, var forza, var truck]) return Verification.Run(fullFolder, forza, truck);
        if (args is ["--verify", var folder]) return Verification.Run(folder);
        if (args is ["--diagnostics"]) { Diagnostics.SaveFromDialog(); return 0; }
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
                { MessageBox.Show(Engine.Friendly(error), "G7 PRO"); return 1; }
            }
            using var lockout = new Mutex(false, @"Global\OpenBot.G7ProWheelM1.Control");
            if (!MainWindow.TryTake(lockout))
            { MessageBox.Show("请先停止正在运行的方向盘程序。", "G7 PRO"); return 1; }
            try { MessageBox.Show(ServiceAccess.Run("remove"), "G7 PRO"); return 0; }
            catch (Exception error) { MessageBox.Show(Engine.Friendly(error), "G7 PRO"); return 1; }
            finally { lockout.ReleaseMutex(); }
        }

        var window = new MainWindow(new Profiles(Diagnostics.Root));
        if (args is ["--start"]) window.Loaded += (_, _) => window.BeginHardware();
        return app.Run(window);
    }
}
