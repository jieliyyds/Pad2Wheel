using System.IO.Ports;
using System.Threading.Channels;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace Pad2Wheel.Matrix;

internal static class WindowsLinks
{
    private static readonly Guid Service = new("c8440200-8bed-4a25-a955-7c5d82553f12");
    private static readonly Guid Data = new("c8440201-8bed-4a25-a955-7c5d82553f12");
    internal static string[] UsbPorts() => SerialPort.GetPortNames().Order(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static async Task<ulong[]> Discover(CancellationToken token)
    {
        const string addressField = "System.Devices.Aep.DeviceAddress";
        var seen = new HashSet<ulong>();
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, e) =>
        {
            if (e.Advertisement.ServiceUuids.Contains(Service) || e.Advertisement.LocalName == "MatrixGyro")
                lock (seen) seen.Add(e.BluetoothAddress);
        };
        watcher.Start();
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var selector = BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            var linked = DeviceInformation.FindAllAsync(selector, new[] { addressField }, DeviceInformationKind.AssociationEndpoint)
                .AsTask(lookup.Token);
            await Task.Delay(5000, token);
            if (linked.IsCompletedSuccessfully)
            {
                foreach (var item in await linked)
                    if (item.Name.Equals("MatrixGyro", StringComparison.OrdinalIgnoreCase) &&
                        item.Properties.TryGetValue(addressField, out var value) && value is string address &&
                        ParseAddress(address, out ulong result))
                        lock (seen) seen.Add(result);
            }
            if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Aborted)
                throw new IOException("蓝牙扫描不可用，请检查适配器是否已开启。");
        }
        finally { lookup.Cancel(); watcher.Stop(); }
        lock (seen) return seen.Order().ToArray();
    }

    internal static bool ParseAddress(string text, out ulong address) =>
        ulong.TryParse(text.Replace(":", "").Replace("-", ""), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out address) && address is > 0 and <= 0xffffffffffff;

    internal static async Task ReadUsb(string name, ChannelWriter<Received> output, CancellationToken token)
    {
        using var serial = new SerialPort(name, 115200, Parity.None, 8, StopBits.One);
        serial.Open();
        using var cancel = token.Register(() => { try { serial.Close(); } catch (IOException) { } });
        var decoder = new SerialFrames();
        byte[] bytes = new byte[256];
        while (!token.IsCancellationRequested)
        {
            int n = await serial.BaseStream.ReadAsync(bytes.AsMemory(), token);
            if (n == 0) throw new IOException("串口已断开。");
            for (int i = 0; i < n; i++)
                if (decoder.Append(bytes[i]) is Packet packet)
                    output.TryWrite(new(packet, Environment.TickCount64));
        }
    }

    internal static async Task ReadBle(ulong address, ChannelWriter<Received> output, CancellationToken token)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(8));
        using var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(setup.Token)
            ?? throw new IOException("无法访问选中的开发板。");
        var services = await device.GetGattServicesForUuidAsync(Service, BluetoothCacheMode.Uncached).AsTask(setup.Token);
        if (services.Status != GattCommunicationStatus.Success || services.Services.Count != 1)
            throw new IOException("所选设备没有兼容的 MatrixGyro 服务。");
        using var service = services.Services[0];
        var chars = await service.GetCharacteristicsForUuidAsync(Data, BluetoothCacheMode.Uncached).AsTask(setup.Token);
        if (chars.Status != GattCommunicationStatus.Success || chars.Characteristics.Count != 1)
            throw new IOException("所选设备没有 MatrixGyro 转向通知。");
        var item = chars.Characteristics[0];
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(BluetoothLEDevice d, object _) { if (d.ConnectionStatus == BluetoothConnectionStatus.Disconnected) lost.TrySetResult(); }
        void OnData(GattCharacteristic _, GattValueChangedEventArgs args)
        {
            try
            {
                if (args.CharacteristicValue.Length != 14 || (DateTimeOffset.UtcNow - args.Timestamp).TotalMilliseconds >= 150) return;
                using var reader = DataReader.FromBuffer(args.CharacteristicValue);
                byte[] bytes = new byte[14];
                reader.ReadBytes(bytes);
                if (Packet.Read(bytes) is Packet packet) output.TryWrite(new(packet, Environment.TickCount64));
            }
            catch (Exception error) when (error is not OutOfMemoryException) { lost.TrySetException(error); }
        }
        item.ValueChanged += OnData;
        device.ConnectionStatusChanged += Changed;
        try
        {
            var result = await item.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(setup.Token);
            if (result != GattCommunicationStatus.Success) throw new IOException("订阅蓝牙通知失败：" + result);
            if (device.ConnectionStatus != BluetoothConnectionStatus.Connected) throw new IOException("开发板已断开。");
            await lost.Task.WaitAsync(token);
            throw new IOException("蓝牙已断开。");
        }
        finally
        {
            item.ValueChanged -= OnData;
            device.ConnectionStatusChanged -= Changed;
        }
    }
}
