namespace G7Pro;

internal enum DriveEnd { Foreground, ControlStall, Phone, Steering, External, Pad, Ambiguous, Gate, Stopped, Error }

internal sealed record DrivingReport(string Game, string Source, DateTimeOffset EndedAt, DriveEnd Reason,
    double Seconds, long Inputs, long Writes, double? LongestInputGapMs)
{
    internal bool EnoughData => Seconds >= 1;
    internal double InputHz => Inputs / Seconds;
    internal double WriteHz => Writes / Seconds;
    internal string EndNote => Reason switch
    {
        DriveEnd.Foreground => "离开当前游戏前台",
        DriveEnd.ControlStall => "输出循环停顿，已触发回中保护",
        DriveEnd.Phone => "手机转向数据中断，已暂停输出",
        DriveEnd.Steering => "转向数据中断或积压，已暂停输出",
        DriveEnd.External => "已分配的外设不可用，已暂停输出",
        DriveEnd.Pad => "手柄输入中断，已暂停输出",
        DriveEnd.Ambiguous => "手柄来源不明确，已暂停输出",
        DriveEnd.Gate => "重新回中、校准或进入待机",
        DriveEnd.Stopped => "控制服务已停止",
        _ => "控制服务因错误停止"
    };
}

// A control cycle can accept several real samples but may only write vJoy once.
internal struct SteeringBatch
{
    internal long First, Last, Longest;
    internal int Count;
    internal void Add(long at)
    {
        if (Count == 0) First = at;
        else Longest = Math.Max(Longest, at - Last);
        Last = at;
        Count++;
    }
}

// Single writer (the control worker). No input values, paths, log files, or network I/O.
// A fixed ring keeps 100 ms counters for at most the last 30 s of the current segment.
internal sealed class DrivingHistory(long frequency)
{
    private const int WindowBuckets = 300;
    private readonly long bucketTicks = Math.Max(1, frequency / 10);
    private struct Bucket { internal long Index, Inputs, Writes, Longest; }
    private readonly Bucket[] window = new Bucket[WindowBuckets + 1];
    private string game, source;
    private long began, latestObservation, lastInput;
    internal DrivingReport Previous { get; private set; }

    internal void Cycle(long now, long observedAt, string profile, string steering, SteeringBatch samples,
        bool live, bool wrote, DriveEnd? end = null)
    {
        // The caller may switch straight from one eligible game to another.
        if (end.HasValue || !live)
            End(now, end ?? (profile is null ? DriveEnd.Foreground : DriveEnd.Gate));
        if (live) Observe(observedAt, profile, steering, samples, wrote);
    }

    private void Observe(long now, string profile, string steering, SteeringBatch samples, bool wrote)
    {
        if (game is null)
        {
            if (!wrote) return;
            game = profile;
            source = steering;
            began = now;
            lastInput = 0;
            Array.Clear(window);
            // The sample(s) used to arm the output arrived before this segment opened.
            samples = default;
        }
        latestObservation = now;
        if (samples.Count == 0 && !wrote) return;
        long index = (now - began) / bucketTicks;
        ref Bucket bucket = ref window[index % window.Length];
        if (bucket.Index != index) bucket = new Bucket { Index = index };
        bucket.Inputs += samples.Count;
        if (wrote) bucket.Writes++;
        if (samples.Count == 0) return;
        bucket.Longest = Math.Max(bucket.Longest, samples.Longest);
        if (lastInput != 0)
            bucket.Longest = Math.Max(bucket.Longest, samples.First - lastInput);
        lastInput = samples.Last;
    }

    internal void End(long now, DriveEnd reason, DateTimeOffset? endedAt = null)
    {
        if (game is null) return;
        // Start at the first complete bucket in the last 30 seconds. Rates use the
        // actual window length, not a fixed denominator that includes idle time.
        // If the whole control loop stalled, stop the measured period at the
        // previous active observation instead of grading seconds we didn't observe.
        long elapsed = (reason == DriveEnd.ControlStall ? latestObservation : Math.Max(now, latestObservation)) - began;
        long span = WindowBuckets * bucketTicks;
        long first = elapsed <= span ? 0 : 1 + (elapsed - span - 1) / bucketTicks;
        long inputs = 0, writes = 0, longest = 0;
        foreach (var bucket in window)
        {
            if (bucket.Index < first) continue;
            inputs += bucket.Inputs;
            writes += bucket.Writes;
            longest = Math.Max(longest, bucket.Longest);
        }
        Previous = new(game, source, endedAt ?? DateTimeOffset.Now, reason, (elapsed - first * bucketTicks) / (double)frequency,
            inputs, writes, longest > 0 ? longest * 1000d / frequency : null);
        game = source = null;
    }
}
