namespace G7Pro;

internal static partial class Verification
{
    private static void TestDrivingReport()
    {
        var h = new DrivingHistory(1000);
        const string a = "地平线 4", b = "欧洲卡车模拟 2";
        var stamp = new DateTimeOffset(2026, 12, 15, 22, 35, 0, TimeSpan.FromHours(8));
        SteeringBatch Batch(params long[] ticks)
        {
            SteeringBatch samples = default;
            foreach (long tick in ticks) samples.Add(tick);
            return samples;
        }
        void Cycle(long ms, string game, bool live, bool wrote, params long[] samples) =>
            h.Cycle(ms, ms, game, "手柄", Batch(samples), live, wrote);

        Cycle(40, a, false, false, 30, 40);
        Cycle(60, a, true, false, 55, 60);
        h.End(90, DriveEnd.Gate, stamp);
        Require(h.Previous is null, "no report without an actual successful driving write");

        Cycle(100, a, true, true, 95, 100);
        for (int ms = 116; ms < 1100; ms += 16)
            Cycle(ms, a, true, true, ms - 8, ms);
        Cycle(1100, null, false, false, 1096, 1100);
        var first = h.Previous;
        Require(first.Game == a && first.EnoughData && first.InputHz == 124 && first.WriteHz == 63 &&
            first.LongestInputGapMs == 8 && first.Reason == DriveEnd.Foreground,
            "counts accepted samples separately from actual writes, not pre-arm or standby; no fixed 60 Hz ceiling");
        Cycle(4500, null, false, false, 4500);
        h.End(4700, DriveEnd.Stopped, stamp);
        Require(ReferenceEquals(first, h.Previous), "idle until restart must not rewrite the previous drive");

        // A second ready game and a manual re-arm must start a clean segment.
        Cycle(5100, a, true, true, 5100);
        Cycle(5200, a, true, true, 5200);
        h.Cycle(5320, 5320, b, "手机", Batch(5320), true, true, DriveEnd.Foreground);
        Require(h.Previous.Game == a && !h.Previous.EnoughData && h.Previous.Writes == 2,
            "direct game switch replaces the old report even if the new session has already started");
        Cycle(5340, b, true, false, 5340); // count accepted input without inventing a write
        Cycle(5350, b, true, true, 5350);
        Cycle(5390, b, true, true, 5390);
        h.End(6520, DriveEnd.Phone, stamp);
        Require(h.Previous.Game == b && h.Previous.Source == "手机" && h.Previous.EndedAt == stamp &&
            h.Previous.Reason == DriveEnd.Phone && h.Previous.Inputs == 3 &&
            h.Previous.Writes == 3 && h.Previous.LongestInputGapMs == 40,
            "counts independent streams, uses the largest accepted gap, and retains the real end reason");

        // Several full wraps: an old burst or gap must disappear from the recent window.
        Cycle(7_000, b, true, true, 7000);
        Cycle(7_004, b, true, true, 7004);
        Cycle(7_124, b, true, true, 7124);
        for (long ms = 7_128; ms < 107_000; ms += 4)
            Cycle(ms, b, true, true, ms);
        h.End(107_000, DriveEnd.Stopped, stamp);
        Require(h.Previous.Seconds == 30 && h.Previous.InputHz == 250 && h.Previous.WriteHz == 250 &&
            h.Previous.LongestInputGapMs == 4, "rolling period discards old counts and old maximum after wrap");

        Cycle(112_000, a, true, true, 112000);
        Cycle(112_011, a, true, true, 112011);
        Cycle(112_021, a, true, false, 112021);
        h.End(130_000, DriveEnd.ControlStall, stamp);
        Require(h.Previous.Seconds == .021 && !h.Previous.EnoughData && h.Previous.Reason == DriveEnd.ControlStall,
            "a stalled worker is not measured as extra seconds of driving");

        // Use the same real gate as the runtime, including refusal at a held
        // throttle and loss of fresh motion. The recorder does not open the gate.
        var clock = System.Diagnostics.Stopwatch.Frequency;
        var d = new DriveSession(false, true);
        var gated = new DrivingHistory(clock);
        long tick = 2 * clock;
        d.AcceptAbsolute(new(tick, default, default), 0);
        Require(d.Center(true, default), "absolute axis fixture centered");
        bool pressed = d.MaySend(true, new() { Throttle = 200 });
        gated.Cycle(tick, tick, a, "外设", Batch(tick), pressed, false);
        Require(!pressed && gated.Previous is null, "a held control must not start the report or output");
        bool armed = d.MaySend(true, default);
        gated.Cycle(tick, tick, a, "外设", Batch(tick), armed, true);
        long lostAt = tick + clock;
        bool fresh = d.UpdateInput(lostAt, true, false, default);
        bool stillLive = d.MaySend(fresh, default);
        gated.Cycle(lostAt, lostAt, a, "外设", default, stillLive, false, DriveEnd.Steering);
        Require(!stillLive && gated.Previous is { Writes: 1, Inputs: 0, Reason: DriveEnd.Steering },
            "only the successful active write is recorded and loss closes history without bypassing the gate");
        Console.WriteLine("PASS: driving report arm/standby, accepted vs written, segment rollover, bounded 30 s, stalls, and real gate loss.");
    }
}
