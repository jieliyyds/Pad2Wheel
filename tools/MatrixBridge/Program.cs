using System.Threading.Channels;
using Pad2Wheel.Matrix;

using var stop = new CancellationTokenSource();
int interrupted = 0;
Console.CancelKeyPress += (_, e) => { e.Cancel = true; Interlocked.Exchange(ref interrupted, 1); stop.Cancel(); };
try
{
    string[] choice = args;
    if (choice.Length == 0)
    {
        Console.WriteLine("Pad2Wheel · Matrix 转向（可选）\n只接你选的那一台，不自动切换。\n1 = USB 串口   2 = 蓝牙   其它 = 退出");
        var mode = Console.ReadLine()?.Trim();
        if (mode is not ("1" or "2")) return 0;
        string[] options;
        if (mode == "1") options = WindowsLinks.UsbPorts();
        else
        {
            Console.WriteLine("正在扫描 MatrixGyro，请稍等…");
            options = (await WindowsLinks.Discover(stop.Token)).Select(a => a.ToString("X12")).ToArray();
        }
        for (int i = 0; i < options.Length; i++) Console.WriteLine($"{i + 1} = {options[i]}");
        if (options.Length == 0) throw new IOException("没找到设备。请确认数据线或蓝牙，再重新打开。");
        Console.WriteLine("只选自己的开发板。输入上面显示的序号：");
        if (!int.TryParse(Console.ReadLine(), out int index) || index < 1 || index > options.Length) return 0;
        Console.WriteLine("转向轴 X / Y / Z，默认 Z；如方向相反可稍后在设备分配反向。");
        string axis = Console.ReadLine()?.Trim().ToUpperInvariant();
        choice = [mode == "1" ? "--usb" : "--ble", options[index - 1], string.IsNullOrEmpty(axis) ? "Z" : axis];
    }
    if (choice.Length == 1 && choice[0] == "--help")
    {
        Console.WriteLine("Pad2Wheel.Matrix.exe [--usb COMn | --ble 十二位地址] [X|Y|Z] [--reverse]");
        return 0;
    }
    if (choice.Length is < 2 or > 4 || choice.Length == 4 && choice[3] != "--reverse")
        throw new ArgumentException("请使用 --help 查看启动格式。");
    int selected = choice.ElementAtOrDefault(2)?.ToUpperInvariant() switch
        { "X" => 0, "Y" => 1, "Z" or null => 2, _ => throw new ArgumentException("轴必须是 X、Y 或 Z。") };
    // There is no absolute position sensor in the compatible packet. Without
    // an actual user confirming the physical position, never auto-accept zero.
    if (Console.IsInputRedirected) throw new ArgumentException("归零需要现场确认，请从交互式终端启动。");
    Console.WriteLine("把方向盘摆正、让开发板完全停稳，再按 Enter 确认。等到提示零点已设定前不要转动；输入其它内容退出。");
    if (Console.ReadLine() != "" || stop.IsCancellationRequested) return 0;
    var frames = Channel.CreateBounded<Received>(new BoundedChannelOptions(48) { FullMode = BoundedChannelFullMode.DropOldest });
    var turns = Channel.CreateBounded<Turn>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    Console.WriteLine("等待连续有效样本，暂未输出转向。Pad2Wheel 本机桥接名：matrix-gyro。");
    Task link = choice[0] switch
    {
        "--usb" when WindowsLinks.UsbPorts().Contains(choice[1], StringComparer.OrdinalIgnoreCase) =>
            WindowsLinks.ReadUsb(choice[1], frames.Writer, stop.Token),
        "--ble" when WindowsLinks.ParseAddress(choice[1], out var address) =>
            WindowsLinks.ReadBle(address, frames.Writer, stop.Token),
        _ => throw new ArgumentException("端口不存在或蓝牙地址格式不正确。")
    };
    var motion = new Motion(selected, choice.Length == 4);
    async Task Track()
    {
        long start = Environment.TickCount64;
        bool noted = false;
        while (!stop.IsCancellationRequested)
        {
            long now = Environment.TickCount64;
            if (!noted && now - start >= 12000)
                throw new IOException("未通过零点校准。请让开发板完全停稳，检查转向轴，再重新启动。");
            int wait = motion.LastAt is long last ? Motion.Timeout - (int)(now - last) : 12000 - (int)(now - start);
            if (wait <= 0) throw new IOException("开发板数据中断；连接已关闭。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(wait);
            Received frame;
            try { frame = await frames.Reader.ReadAsync(timeout.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            { throw new IOException("未收到有效开发板数据；连接已关闭。"); }
            if (motion.Offer(frame, Environment.TickCount64) is not Turn next) continue;
            if (!noted) { noted = true; Console.WriteLine("已识别开发板，零点已设定。到 Pad2Wheel 启用这一路，再手动回中。"); }
            turns.Writer.TryWrite(next);
        }
    }
    Task track = Track();
    Task pipe = MatrixPipe.Serve(turns.Reader, stop.Token);
    try { await await Task.WhenAny(link, track, pipe); }
    finally
    {
        var stopping = stop.CancelAsync();
        try { await Task.WhenAll(link, track, pipe, stopping).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception) { /* the winning task above determines the reported result */ }
    }
    return 0;
}
catch (OperationCanceledException) when (Volatile.Read(ref interrupted) == 1) { return 0; }
catch (Exception error)
{
    Console.Error.WriteLine("已停止 Matrix 接入：" + (error is OperationCanceledException ? "连接超时，请检查开发板。" : error.Message));
    if (args.Length == 0 && !Console.IsInputRedirected) { Console.WriteLine("按 Enter 关闭。"); Console.ReadLine(); }
    return 1;
}
