using G7Probe;

namespace G7Pro;

// Owns one COM reference for each distinct, proven candidate until a completed
// observation transfers exactly one. Device paths never enter logs.
internal sealed class G7Discovery(Func<nint, int> retain, Func<nint, int> release, ushort product=0x109C) : IDisposable
{
    private readonly object sync = new();
    private readonly Dictionary<nint, string> seen = new();
    private bool disrupted, fault, complete;

    internal readonly record struct Match(nint Device, string PhysicalRoot);
    internal int Count { get { lock (sync) return seen.Count; } }

    internal void Connected(nint device, string physicalRoot)
    {
        if (device == 0 || product is not (0x1004 or 0x109C) || !TargetIdentity.OwnPhysicalDevice(physicalRoot, product)) return;
        lock (sync)
        {
            if (complete) return;
            if (seen.TryGetValue(device, out string previous))
            {
                if (!string.Equals(previous, physicalRoot, StringComparison.OrdinalIgnoreCase)) disrupted = true;
                return;
            }
            retain(device);
            try { seen.Add(device, physicalRoot); }
            catch { release(device); throw; }
        }
    }

    internal void Disconnected(nint device)
    {
        lock (sync)
            if (!complete && seen.ContainsKey(device)) disrupted = true;
    }

    internal void Fault()
    {
        lock (sync)
            if (!complete) fault = true;
    }

    internal static void ObserveWindow(CancellationToken cancel, Action<CancellationToken> testWait = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (testWait != null) testWait(cancel);
        else cancel.WaitHandle.WaitOne(1000);
        cancel.ThrowIfCancellationRequested();
    }

    // Call only after stopping and unregistering notifications.
    internal Match Take(CancellationToken cancel, Func<UserIssue> missing = null)
    {
        cancel.ThrowIfCancellationRequested();
        lock (sync)
        {
            cancel.ThrowIfCancellationRequested();
            if (complete) throw new InvalidOperationException("GameInput discovery already ended.");
            complete = true;
            if (fault)
                throw new UserIssue("GameInput 没能核对手柄或它的物理连接。没有输出。");
            if (seen.Count > 1 || disrupted)
                throw new UserIssue("GameInput 找到多个匹配的 G7 Pro 接收器，或连接在识别时发生变化。没有输出。");
            if (seen.Count == 0)
                throw (missing?.Invoke() ??
                    new UserIssue("Xbox 接口没有找到手柄，GameInput 也没有找到可与体感配对的 G7 Pro 2.4G 接收器。"));
            var only = seen.Single();
            seen.Clear(); // the caller directly owns this acquired reference
            return new(only.Key, only.Value);
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            complete = true;
            foreach (nint device in seen.Keys) release(device);
            seen.Clear();
        }
    }
}
