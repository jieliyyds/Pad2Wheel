using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace G7Probe
{
    internal struct Vec
    {
        internal readonly double X, Y, Z;
        internal Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
        internal double Length { get { return Math.Sqrt(Dot(this, this)); } }
        internal Vec Unit { get { return this * (1 / Length); } }
        internal static double Dot(Vec x, Vec y) { return x.X * y.X + x.Y * y.Y + x.Z * y.Z; }
        internal static Vec Cross(Vec a, Vec b) { return new Vec(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
        public static Vec operator +(Vec a, Vec b) { return new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Vec operator -(Vec a, Vec b) { return new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Vec operator *(Vec a, double b) { return new Vec(a.X * b, a.Y * b, a.Z * b); }
    }

    internal struct Frame
    {
        internal readonly long At;
        internal readonly Vec Gyro, Accel;
        internal Frame(long at, Vec gyro, Vec accel) { At = at; Gyro = gyro; Accel = accel; }
        internal static double Seconds(long a, long b) { return (a - b) / (double)Stopwatch.Frequency; }
    }

    internal sealed class Calibration
    {
        internal readonly Vec Bias, Spin, Normal;
        internal readonly double OneG, Scale;
        internal readonly int HandheldRange;

        private Calibration(Vec bias, Vec spin, Vec normal, double oneG, double scale, int handheldRange = 120)
        {
            Bias = bias; Spin = spin; Normal = normal; OneG = oneG; Scale = scale; HandheldRange = handheldRange;
        }

        internal static Vec Still(List<Frame> data)
        {
            if (data.Count < 30 || Frame.Seconds(data[data.Count - 1].At, data[0].At) < 0.7)
                throw new UserIssue("静置时间不够，请保持不动再试。");
            Vec g = new Vec(), a = new Vec();
            foreach (Frame f in data) { g += f.Gyro; a += f.Accel; }
            g *= 1.0 / data.Count;
            a *= 1.0 / data.Count;
            if (a.Length < 100 || g.Length > 100)
                throw new UserIssue("静置时手柄还在动，或没读到重力。请放稳再试。");
            foreach (Frame f in data)
                if ((f.Gyro - g).Length > 120 || (f.Accel - a).Length > 0.10 * a.Length)
                    throw new UserIssue("静置时手柄有晃动，请放稳再试。");
            return g;
        }

        internal static Calibration FromTurn(List<Frame> still, List<Frame> turn)
        {
            Vec bias = Still(still), integrated = new Vec(), normal = new Vec();
            double oneG = 0, totalMotion = 0;
            foreach (Frame f in still) oneG += f.Accel.Length;
            oneG /= still.Count;
            if (turn.Count < 60 || Frame.Seconds(turn[turn.Count - 1].At, turn[0].At) < 1.5)
                throw new UserIssue("请用至少两秒缓慢转一整圈。");
            for (int i = 1; i < turn.Count; i++)
            {
                Frame prev = turn[i - 1], next = turn[i];
                RequireGravity(next.Accel, oneG);
                double dt = Frame.Seconds(next.At, prev.At);
                if (dt < 0 || dt > 0.10)
                    throw new UserIssue("校准时数据卡顿，请停稳后重新校准。");
                Vec step = (prev.Gyro + next.Gyro - bias * 2) * (dt * 0.5);
                integrated += step;
                totalMotion += step.Length;
                normal += Vec.Cross(prev.Accel.Unit, next.Accel.Unit);
            }
            RequireGravity(turn[0].Accel, oneG);
            if (integrated.Length < 350 || integrated.Length < 0.84 * totalMotion || normal.Length < 2)
                throw new UserIssue("没认出一整圈。请像转竖着的方向盘那样，同方向慢转。");

            Vec axis = normal.Unit;
            Vec first = Project(turn[0].Accel, axis);
            if (first.Length < 0.55 * oneG || Vec.Dot(first.Unit, Project(turn[turn.Count - 1].Accel, axis).Unit) < 0.96)
                throw new UserIssue("起点终点没有对齐，或手柄平面太平。请竖着转并回到记号。");
            double previous = 0, travelled = 0, reversed = 0;
            foreach (Frame f in turn)
            {
                Vec p = Project(f.Accel, axis);
                if (p.Length < 0.55 * oneG) throw new UserIssue("方向盘的平面变了太多，请重做校准。");
                double angle = Phase(first, p, axis);
                double delta = Wrap(angle - previous);
                travelled += delta;
                if (delta < 0) reversed -= delta;
                previous = angle;
            }
            if (travelled < 340 || travelled > 380 || reversed > 55)
                throw new UserIssue("请从记号出发，顺时针转一整圈，再停回同一个记号。");
            return new Calibration(bias, integrated.Unit, axis, oneG, travelled / integrated.Length);
        }

        internal static Calibration FromShortTurn(List<Frame> still, List<Frame> turn)
        {
            Vec bias = Still(still);
            if (turn.Count < 30) return null;

            Vec start = new Vec(), finish = new Vec();
            foreach (Frame f in still) start += f.Accel;
            start *= 1.0 / still.Count;
            double oneG = start.Length;
            int last = turn.Count - 1;
            int finishAt = last;
            while (finishAt > 0 && Frame.Seconds(turn[last].At, turn[finishAt].At) < 0.45) finishAt--;
            if (last - finishAt < 8 || finishAt == 0) return null;
            for (int i = finishAt; i <= last; i++)
            {
                Frame f = turn[i];
                if ((f.Gyro - bias).Length > 85 || (f.Accel - turn[last].Accel).Length > 0.05 * oneG)
                    return null;
                finish += f.Accel;
            }
            finish *= 1.0 / (last - finishAt + 1);
            Vec begin = start.Unit, end = finish.Unit;
            // The user holds a short arc at its endpoint. Close the gravity path with its chord.
            if (Vec.Dot(begin, end) > Math.Cos(32 * Math.PI / 180)) return null;

            Vec normal = Vec.Cross(end, begin), integrated = new Vec(), prior = begin;
            double magnitude = 0, gaps = 0;
            for (int i = 0; i <= finishAt; i++)
            {
                Frame f = turn[i];
                RequireGravity(f.Accel, oneG);
                Vec next = f.Accel.Unit;
                normal += Vec.Cross(prior, next);
                prior = next;
                if (i == 0) continue;
                Frame before = turn[i - 1];
                double dt = Frame.Seconds(f.At, before.At);
                if (dt <= 0 || dt >= Steering.Timeout)
                    throw new UserIssue("校准时体感断开了，请放回正中再试。");
                if (dt > Steering.MaximumGap) gaps += dt;
                Vec step = (before.Gyro + f.Gyro - bias * 2) * (dt * 0.5);
                integrated += step;
                magnitude += step.Length;
            }
            normal += Vec.Cross(prior, end);
            if (gaps > 0.25 || normal.Length < 0.015 || integrated.Length < 75 || integrated.Length < magnitude * 0.80)
                throw new UserIssue("请让手柄近似竖直，只往右慢转一次，到了右边再停稳。");

            Vec axis = normal.Unit;
            Vec first = Project(start, axis), final = Project(finish, axis);
            double angle = Phase(first, final, axis);
            if (first.Length < 0.70 * oneG || final.Length < 0.70 * oneG || angle < 32 || angle > 110)
                throw new UserIssue("请竖着握手柄，向右转大约 60°，不用转一整圈。");

            double initialComponent = Vec.Dot(axis, begin);
            double previous = 0, reversed = 0;
            for (int i = 0; i <= finishAt; i++)
            {
                Vec sample = turn[i].Accel;
                if (Math.Abs(Vec.Dot(axis, sample.Unit) - initialComponent) > 0.17)
                    throw new UserIssue("转动时手柄前后倾斜太多，请像转方向盘那样向右转。");
                double phase = Phase(first, Project(sample, axis), axis);
                reversed += Math.Max(0, -Wrap(phase - previous));
                previous = phase;
            }
            if (reversed > Math.Max(11, angle * 0.25))
                throw new UserIssue("请只往右转一次，先不要转回中间。");
            return new Calibration(bias, integrated.Unit, axis, oneG, angle / integrated.Length,
                (int)Math.Round(angle * 2));
        }
        private static void RequireGravity(Vec accel, double oneG)
        {
            if (accel.Length < 0.78 * oneG || accel.Length > 1.22 * oneG)
                throw new UserIssue("转动时晃动太大，请慢一点并保持方向盘平面。");
        }

        internal static Vec Project(Vec v, Vec axis) { return v - axis * Vec.Dot(v, axis); }

        internal static double Phase(Vec first, Vec now, Vec axis)
        {
            return Math.Atan2(Vec.Dot(axis, Vec.Cross(first, now)), Vec.Dot(first, now)) * (180 / Math.PI);
        }

        internal static double Wrap(double x)
        {
            return x - 360 * Math.Floor((x + 180) / 360);
        }
    }

    internal sealed class Steering
    {
        internal const double MaximumGap = 0.055, Timeout = 0.25;
        private readonly Calibration cal;
        private Vec zero;
        private long last;
        private double lastRate;
        private double angle;
        internal bool Centered { get; private set; }
        internal double Angle { get { return angle; } }

        internal Steering(Calibration calibration) { cal = calibration; }

        internal bool Center(Frame frame)
        {
            Vec plane = Calibration.Project(frame.Accel, cal.Normal);
            double length = frame.Accel.Length;
            if (plane.Length < 0.55 * cal.OneG || length < 0.85 * cal.OneG || length > 1.15 * cal.OneG ||
                (frame.Gyro - cal.Bias).Length * cal.Scale > 8)
                return false;
            zero = plane.Unit;
            angle = 0;
            last = frame.At;
            lastRate = Rate(frame);
            Centered = true;
            return true;
        }

        internal bool TryResumeNearCenter(Frame frame)
        {
            // Gravity gives an angle within a single revolution. A gap far from
            // the centered revolution must still be resolved by the driver.
            if (!Centered || Math.Abs(angle) >= 180) return false;
            Vec plane = Calibration.Project(frame.Accel, cal.Normal);
            double length = frame.Accel.Length;
            if (plane.Length < 0.70 * cal.OneG || length < 0.90 * cal.OneG || length > 1.10 * cal.OneG ||
                (frame.Gyro - cal.Bias).Length * cal.Scale > 8)
                return false;
            double position = Calibration.Phase(zero, plane, cal.Normal);
            if (Math.Abs(position) > 3) return false;
            angle = position;
            last = frame.At;
            lastRate = Rate(frame);
            return true;
        }

        internal void Invalidate() { angle = 0; Centered = false; }

        internal void Update(Frame frame)
        {
            if (!Centered) return;
            double dt = Frame.Seconds(frame.At, last);
            if (dt <= 0) return;
            if (dt >= Timeout) { Invalidate(); return; }
            double rate = Rate(frame);
            last = frame.At;
            double previousRate = lastRate;
            lastRate = rate;
            if (dt > MaximumGap) return;

            double predicted = angle + (rate + previousRate) * 0.5 * dt;
            double norm = frame.Accel.Length;
            Vec projected = Calibration.Project(frame.Accel, cal.Normal);
            if (norm >= 0.86 * cal.OneG && norm <= 1.14 * cal.OneG && projected.Length > 0.55 * cal.OneG)
            {
                double error = Calibration.Wrap(Calibration.Phase(zero, projected, cal.Normal) - predicted);
                if (Math.Abs(error) < 85)
                    predicted += Clamp(error * Math.Min(1, dt * 5), -1.5, 1.5);
            }
            angle = predicted;
        }

        private double Rate(Frame f) { return Clamp(Vec.Dot(f.Gyro - cal.Bias, cal.Spin) * cal.Scale, -1000, 1000); }

        internal double Output(int range)
        {
            if (!Centered || Math.Abs(angle) <= 1.5) return 0;
            return Clamp(Math.Sign(angle) * (Math.Abs(angle) - 1.5) / (range / 2.0 - 1.5), -1, 1);
        }

        internal static double Clamp(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }

    internal sealed class LiveGate
    {
        internal bool Active { get; private set; }
        internal void Reset() { Active = false; }
        internal bool Check(bool centered, bool uniquePad, double age, byte throttle, byte brake)
        {
            if (!centered || !uniquePad || age < 0 || age >= Steering.Timeout) return Active = false;
            if (!Active && throttle <= 3 && brake <= 3) Active = true;
            return Active;
        }
    }
}

