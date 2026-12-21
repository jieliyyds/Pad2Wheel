using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.Win32;

namespace G7Pro;

internal static class Diagnostics
{
    internal static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenBot", "Pad2Wheel-Labs", "Direwolf4Receiver");
    private static readonly object Sync = new();
    private const string TraceName = "g7pro-trace.txt";

    internal static void Write(string stage, Exception error = null, string root = null)
    {
        try
        {
            lock (Sync)
            {
                string folder = root ?? Root;
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, TraceName);
                if (File.Exists(path) && new FileInfo(path).Length > 128 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} PID={Environment.ProcessId} {stage}";
                if (error is not null)
                    line += $" {error.GetType().FullName} 0x{error.HResult:X8}\n" + new StackTrace(error, fNeedFileInfo: false);
                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void SaveFromDialog()
    {
        var dialog = new SaveFileDialog
        {
            FileName = "Pad2Wheel-闪退诊断.txt", Filter = "文本文件 (*.txt)|*.txt", AddExtension = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, BuildReport(Root));
            System.Windows.MessageBox.Show("已保存诊断。", "Pad2Wheel");
        }
        catch (Exception error)
        {
            System.Windows.MessageBox.Show(Engine.Friendly(error), "Pad2Wheel");
        }
    }

    internal static string BuildReport(string root)
    {
        Version version = Assembly.GetExecutingAssembly().GetName().Version;
        var lines = new List<string> { $"Pad2Wheel {version} | {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}",
            $"Windows {Environment.OSVersion.Version}", "", "最近的 Pad2Wheel 程序阶段" };
        var trace = Path.Combine(root, TraceName);
        if (File.Exists(trace + ".previous")) lines.AddRange(File.ReadLines(trace + ".previous").TakeLast(80));
        if (File.Exists(trace)) lines.AddRange(File.ReadLines(trace).TakeLast(160));
        lines.Add("");
        lines.Add("最近两天 Windows 记录的 Pad2Wheel 崩溃");
        const string query = "*[System[Provider[@Name='Application Error'] and EventID=1000 and " +
            "TimeCreated[timediff(@SystemTime) <= 172800000]] and EventData[Data[@Name='AppName']='Pad2Wheel.exe' or Data[@Name='AppName']='G7Pro.exe' " +
            "or Data[@Name='AppName']='G7Pro.Motion.exe']]";
        try
        {
            using var events = new EventLogReader(new EventLogQuery("Application", PathType.LogName, query) { ReverseDirection = true });
            int count = 0;
            while (count < 12)
            {
                using var record = events.ReadEvent();
                if (record is null) break;
                lines.Add($"{record.TimeCreated:yyyy-MM-dd HH:mm:ss} {FormatEvent(record.ToXml())}");
                count++;
            }
            if (count == 0) lines.Add("未找到相应崩溃记录。");
        }
        catch (EventLogException error) { lines.Add($"读取 Windows 崩溃记录失败：0x{error.HResult:X8}"); }
        catch (UnauthorizedAccessException) { lines.Add("当前 Windows 账户无法读取应用事件日志。"); }
        return string.Join(Environment.NewLine, lines);
    }

    internal static string FormatEvent(string xml)
    {
        var node = XElement.Parse(xml);
        var ns = node.Name.Namespace;
        string Read(string name) => node.Element(ns + "EventData")?.Elements(ns + "Data")
            .FirstOrDefault(item => (string)item.Attribute("Name") == name)?.Value ?? "—";
        return $"{Path.GetFileName(Read("AppName"))} 模块={Path.GetFileName(Read("ModuleName"))} " +
            $"异常={Read("ExceptionCode")} 偏移={Read("FaultingOffset")}";
    }
}
