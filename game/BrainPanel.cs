using Godot;
using static System.MathF;
using P = Godot.Vector2;
using V3 = System.Numerics.Vector3;

namespace FlightLab;

public partial class Instruments
{
    public sealed record BrainWindow(BrainReadout Sample, double[] Raw, float[] Actual, int Gain, int Nonzero);
    readonly record struct Point(float Height, float? Zero, float? Separation, double Wall, LevelAxes Error);
    public readonly List<BrainWindow> BrainWindows = [];
    readonly List<Point> points = [];
    public Action<int>? SelectBrainGain;
    public BrainTrial? FreePreset { get; private set; }
    public int RequestedGain { get; set; }
    string? b1Case;
    bool trained => b1Case != null;
    FeedbackEvent? shock;
    int traceTicks;
    Solver traceEngine;
    bool endurance => traceTicks > 0 && traceTicks != 3600;
    int shownTick;
    ulong refreshBrainAt;
    static readonly Color Grid = new("365061");
    static readonly Color Trace = new("93bfff");
    static readonly string[] Channels = ["俯仰", "滚转", "偏航", "推力"];

    public void ClearBrain()
    {
        BrainSuite = null;
        b1Case = null;
        shock = null;
        traceTicks = 0;
        FreePreset = null;
        BrainWindows.Clear();
        points.Clear();
        shownTick = 0;
        refreshBrainAt = 0;
    }

    public void StartTrace(LevelSuite level, BrainTrial? trial, int gain, Flight start, string? b1, ExperimentRunner run)
    {
        BrainSuite = level;
        b1Case = b1;
        shock = run.Shock;
        traceTicks = run.Duration;
        traceEngine = start.Engine;
        FreePreset = trial;
        RequestedGain = gain;
        points.Add(new(start.Pos.Y, start.Pos.Y, 0, 0, level.Errors(level.Observe(start))));
    }

    // Only committed steps enter the graph. Replay selects a prefix of these arrays.
    public void RecordBrain(ExperimentRunner run, ZeroFlight? zero, double seconds)
    {
        var plane = run.Plane;
        var level = BrainSuite!;
        points.Add(new(plane.Pos.Y, zero == null || zero.Ended ? null : zero.Position.Y,
            zero == null || zero.Ended ? null : V3.Distance(plane.Pos, zero.Position), seconds, level.Errors(level.Observe(plane))));
        if (run.Tick % level.ControlTicks != 1) return;
        int nonzero = BrainWindows.Count == 0 ? 0 : BrainWindows[^1].Nonzero;
        var a = plane.Input;
        BrainWindows.Add(new(run.Latest!, run.LatestDecision!.Raw, [a.Pitch, a.Roll, a.Yaw, a.Thrust],
            run.AppliedGain, nonzero + (a == default ? 0 : 1)));
    }

    void DrawBrain(ExperimentStage stage)
    {
        int latest = replay >= 0 ? replay : count - 1;
        ulong now = Time.GetTicksMsec();
        if (latest < shownTick || replay >= 0 || paused || now >= refreshBrainAt)
        {
            shownTick = latest;
            refreshBrainAt = now + 100;
        }
        int k = shownTick;
        int n = (k + 5) / 6;
        var point = points[k];
        var w = n == 0 ? null : BrainWindows[n - 1];
        int gain = w?.Gain ?? RequestedGain;
        bool pending = replay < 0 && RequestedGain != gain;
        string state = replay >= 0 ? "回放" : stage switch
        {
            ExperimentStage.Loading => "加载全脑",
            ExperimentStage.Closing => "结束中",
            ExperimentStage.Complete => "已结束",
            ExperimentStage.Fault => "已中止",
            _ when paused => "已暂停",
            _ when gain == 0 => "输出已切断",
            _ => "全脑操纵"
        };
        Tile(24, 102, 324, 181, Navy);
        Txt(42, 135, state, 21, gain == 0 ? Coral : Mint);
        Txt(178, 134, $"窗  {n} / {traceTicks / 6}", endurance ? 14 : 16, Snow);
        Txt(42, 165, $"{(shock != null ? "B2" : trained ? "B1" : "A1")}   ·   {(endurance ? "耐久测量" : trained ? "同步控制" : "低速同步")}     {k / 120.0:F1} 秒 / {point.Wall:F1} 秒", endurance ? 14 : 16, Sub);
        if (FreePreset != null)
        {
            Txt(42, 191, $"输出增益  {gain}×", 17, Snow);
            Txt(185, 191, pending ? $"待生效  {RequestedGain}×" : "按 0–4 或点击", 15, pending ? Coral : Sub);
            for (int i = 0; i < BrainTrial.Gains.Count; i++)
            {
                int g = BrainTrial.Gains[i];
                float x = 40 + 59 * i;
                bool on = g == gain;
                Tile(x, 202, 54, 41, on ? g == 0 ? Coral : Mint : Grid, 6);
                Txt(x + 27, 229, $"{g}×", 18, on ? Ink : Snow, true, true);
            }
        }
        else if (shock != null)
        {
            Txt(42, 202, k < shock.Tick ? $"{(shock.Tick - k) / 120.0:F1} 秒后施加扰动" :
                $"扰动后 {(k - shock.Tick) / 120.0:F1} 秒", 19, k < shock.Tick ? Coral : Mint);
            Txt(42, 232, "平滑读出    ·    目标 600 m", 16, Snow);
        }
        else
        {
            Txt(42, 202, trained ? "训练读出    ·    固定 1×" : "原始读出    ·    固定 1×", 19, Mint);
            Txt(42, 232, $"目标 600 m     初始 {points[0].Height:F0} m", 16, Snow);
        }
        Txt(42, 268, $"非零操纵  {w?.Nonzero ?? 0} / {n} 窗", endurance ? 14 : 16, Snow);
        if (point.Wall > 0) Txt(268, 268, $"{k / 120.0 / point.Wall:F2}×", 15, Sub, true);
        DrawAltitude(k, point);
        DrawSignals(n, w);
    }

    void DrawAltitude(int tickIndex, Point here)
    {
        Tile(24, 298, 324, 359, Navy);
        Txt(42, 333, endurance ? "高度历史" : "同初态高度对照", 20, Snow);
        Txt(248, 332, "米", 16, Sub);
        Txt(42, 365, $"实际   {here.Height:F1}", 17, Mint);
        Txt(186, 365, endurance ? "目标   600.0" : here.Zero is float z ? $"零输入   {z:F1}" : "对照已结束", 17, Trace);
        float lo = 600, hi = 600;
        for (int i = 0; i <= tickIndex; i++)
        {
            var p = points[i];
            lo = Min(lo, Min(p.Height, p.Zero ?? p.Height));
            hi = Max(hi, Max(p.Height, p.Zero ?? p.Height));
        }
        lo = Floor((lo - 3) / 5) * 5;
        hi = Ceiling((hi + 3) / 5) * 5;
        float Y(float height) => 484 - 100 * (height - lo) / (hi - lo);
        float X(int tick) => 89 + 240f * tick / traceTicks;
        Txt(41, 390, $"{hi:F0}", 14, Sub, true);
        Txt(41, 488, $"{lo:F0}", 14, Sub, true);
        for (int i = 0; i <= 3; i++)
        {
            float x = 89 + i * 80;
            Line(x, 384, x, 484, Grid, 1);
            Txt(x, 505, $"{i * traceTicks / 360}", 13, Sub, true, true);
        }
        Txt(42, 505, "秒", 14, Sub);
        Line(89, Y(600), 329, Y(600), Sub, 1);
        void Curve(bool reference)
        {
            Color color = reference ? Trace : Mint;
            P last = new(X(0), Y(points[0].Height));
            for (int i = 0; i < tickIndex;)
            {
                i = Math.Min(tickIndex, i + Math.Max(6, traceTicks / 600));
                float? height = reference ? points[i].Zero : points[i].Height;
                if (height == null) break;
                P end = new(X(i), Y(height.Value));
                DrawLine(last, end, color, reference ? 3 : 2, true);
                last = end;
            }
            DrawCircle(last, 3.5f, color);
        }
        if (!endurance) Curve(true);
        Curve(false);
        Txt(42, 539, endurance ? "持续运行    ·    20 Hz" : here.Separation is float d ? $"两机空间距离    {d:F1} m" : "零输入对照已结束", 18, Mint);
        Line(42, 554, 330, 554, Grid, 1);
        Txt(42, 580, "与平飞目标的偏差", 16, Sub);
        var e = here.Error;
        Txt(42, 612, $"高度 {e.HeightM:F1} m", 16, Snow);
        Txt(185, 612, $"空速 {e.AirspeedMps:F1} m/s", 16, Snow);
        Txt(42, 640, $"航向 {e.HeadingDeg:F1}°", 16, Snow);
        Txt(185, 640, $"坡度 {e.BankDeg:F1}°", 16, Snow);
    }

    static string B1Activity(int[] counts, int axis)
    {
        ReadOnlySpan<int> pairs = axis is 0 or 3 ? [0, 1, 3, 5, 8] : [2, 4, 6, 7];
        int active = 0;
        foreach (int pair in pairs)
        {
            if (counts[pair * 2] > 0) active++;
            if (counts[pair * 2 + 1] > 0) active++;
        }
        return $"{active}/{pairs.Length * 2}";
    }

    void DrawSignals(int n, BrainWindow? current)
    {
        float x = W - 348;
        int start = Math.Max(0, n - 120);
        int maxSpikes = 1;
        float maxU = .02f;
        for (int i = start; i < n; i++)
        {
            var w = BrainWindows[i];
            maxSpikes = Math.Max(maxSpikes, w.Sample.Spikes);
            for (int j = 0; j < 4; j++)
                maxU = Max(maxU, Max(Abs(w.Actual[j]), (float)System.Math.Abs(w.Raw[j])));
        }
        float scale = maxU <= .02f ? .02f : maxU <= .05f ? .05f : maxU <= .10f ? .10f :
            maxU <= .25f ? .25f : maxU <= .50f ? .50f : 1;
        var b = current?.Sample;
        Tile(x, 102, 324, 154, Navy);
        Txt(x + 18, 134, "全脑脉冲", 20, Snow);
        Txt(x + 156, 134, b == null ? "等待首窗" : $"{b.Spikes} 次 / 50 ms", 17, Mint);
        float X(int i) => x + 18 + (i - start) * 2.4f;
        Line(x + 18, 197, x + 306, 197, Grid, 1);
        for (int i = start; i < n; i++)
        {
            float h = 48f * BrainWindows[i].Sample.Spikes / maxSpikes;
            if (h > 0) Line(X(i), 197, X(i), 197 - h, Trace, 1.7f);
        }
        Txt(x + 18, 223, b == null ? "完整连接组  v783" :
            $"放电 {b.Active} / 138639   ({b.Active / 138639.0:P3})", 16, Snow);
        Txt(x + 18, 246, $"最近 6 秒     峰值 {((n == 0) ? 0 : maxSpikes)} 次 / 窗", 14, Sub);
        Tile(x, 270, 324, 387, Navy);
        Txt(x + 18, 302, "四轴操纵", 20, Snow);
        Txt(x + 167, 301, $"最近 6 秒   ±{scale * 100:F0}%", 15, Sub);
        Txt(x + 18, 329, trained ? "活跃读出 / 总数" : "读出 + / − Hz", 14, Sub);
        Txt(x + 160, 329, "原始 %", 15, Coral);
        Txt(x + 247, 329, "实际 %", 15, Mint);
        for (int axis = 0; axis < 4; axis++)
        {
            float y = 355 + axis * 77;
            Txt(x + 18, y, Channels[axis], 17, Snow);
            if (b != null)
            {
                string activity = trained ? B1Activity(b.Counts, axis) :
                    $"{20 * b.Counts[axis * 2]}/{20 * b.Counts[axis * 2 + 1]}";
                Txt(x + 63, y, activity, 15, Sub, true);
                Txt(x + 184, y, $"{current!.Raw[axis] * 100:+0.0;-0.0;0.0}", 17, Coral, true, true);
                Txt(x + 270, y, $"{current.Actual[axis] * 100:+0.0;-0.0;0.0}", 17, Mint, true, true);
            }
            float mid = y + 30;
            Line(x + 18, mid, x + 306, mid, Grid, 1);
            for (int i = start; i < n; i++)
            {
                var u = BrainWindows[i];
                float raw = (float)u.Raw[axis] / scale * 20;
                float actual = u.Actual[axis] / scale * 20;
                if (actual != 0) Line(X(i), mid, X(i), mid - actual, Mint, 1.6f);
                if (raw != 0 && raw != actual) DrawCircle(new P(X(i), mid - raw), 1.05f, Coral);
            }
        }
    }
}
