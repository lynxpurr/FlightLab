using Godot;
using static System.MathF;

namespace FlightLab;

public partial class Instruments
{
    void WindPanel(WindRun wind)
    {
        float left = W - 318;
        float x = left + 18;
        float center = left + 147;
        bool highlight = replay < 0 && (paused || f.WindFinished);
        string action = replay >= 0 ? "操作回放" : f.WindFinished ? "R  重试" :
            paused ? wind.Tick == 0 ? "Enter  开始" : "Esc  继续" : "Esc  暂停";
        Tile(left, 102, 294, 566, Navy);
        Tile(left + 7, 109, 137, 39, highlight ? Mint : new Color("23445a"), 7);
        Tile(left + 150, 109, 137, 39, new Color("23445a"), 7);
        Txt(left + 75, 135, action, 17, highlight ? Ink : Snow, false, true);
        Txt(left + 219, 135, $"{(replay >= 0 ? "" : "N  ")}种子 {wind.Profile.Seed}", 16, Sub, false, true);
        Txt(x, 187, wind.Profile.Name, 22, Mint);
        Txt(left + 212, 186, f.Auto.Phase == Leg.Off ? "手动" : "自动驾驶", 16, Sub, false, true);

        string direction = f.Wind.X > 0 ? "向右  →" : f.Wind.X < 0 ? "向左  ←" : "无风";
        Txt(x, 226, $"横风   {direction}", 17, Snow);
        Txt(x + 139, 226, $"{Abs(f.Wind.X):F1} m/s", 22, Coral, true);
        Tile(left + 12, 244, 270, 143, Ink, 7);
        int span = Math.Max(30, (int)Ceiling((float)Math.Max(wind.Tick, wind.Profile.Keys[^1].Tick) / WindConfig.Hz));
        float amplitude = Max(12, wind.Profile.Keys.Max(key => Abs(key.XMps)));
        float X(int step) => x + 27 + 218f * step / WindConfig.Hz / span;
        float Y(float speed) => 306 - speed * 43 / amplitude;
        for (int i = -1; i <= 1; i++)
        {
            float y = Y(amplitude * i);
            Line(X(0), y, x + 245, y, i == 0 ? new Color("7495a9") : new Color("29495d"), 1);
            Txt(x - 1, y + 5, $"{i * amplitude:F0}", 13, Sub, true);
        }
        for (int i = 0; i <= 3; i++)
        {
            int second = span * i / 3;
            float at = X(second * WindConfig.Hz);
            Line(at, 260, at, 350, new Color("29495d"), 1);
            Txt(at, 374, $"{second}s", 14, Sub, true, true);
        }
        // The grey line previews the whole schedule. Only committed steps are in colour.
        void Plot(int last, Color ink)
        {
            int start = 0;
            foreach (var key in wind.Profile.Keys)
            {
                if (key.Tick == 0 || key.Tick >= last) continue;
                Line(X(start), Y(wind.Profile.At(start).X), X(key.Tick), Y(key.XMps), ink, 3);
                start = key.Tick;
            }
            if (last > start) Line(X(start), Y(wind.Profile.At(start).X), X(last), Y(wind.Profile.At(last).X), ink, 3);
        }
        Plot(span * WindConfig.Hz, Sub);
        Plot(wind.Tick, Mint);
        Line(X(wind.Tick), 256, X(wind.Tick), 354, Coral, 1.5f);
        DrawCircle(new(X(wind.Tick), Y(f.Wind.X)), 5, Coral, true, -1, true);

        Txt(x, 419, "地速   m/s", 16, Sub);
        Txt(x + 135, 419, "空速   m/s", 16, Sub);
        Txt(x, 450, $"{f.GroundSpeed:F1}", 25, Snow, true);
        Txt(x + 135, 450, $"{f.Speed:F1}", 25, Mint, true);
        Txt(x, 491, "中线横偏", 17, Sub);
        Txt(x + 135, 491, $"{f.Pos.X:+0.0;-0.0;0.0} m", 20, Snow, true);
        Line(x, 518, x + 258, 518, new Color("426379"), 5);
        Line(center, 508, center, 528, Mint, 2);
        DrawCircle(new(center + 125 * Math.Clamp(f.Pos.X / (Flight.StripWidth / 2), -1, 1), 518), 6, Coral);
        Line(x, 551, x + 258, 551, new Color("39566d"), 1);

        string stage = f.WindFinished ? f.WindOutcome : f.Auto.Label;
        Txt(x, 587, stage, 21, f.Auto.Phase == Leg.Escape ? Coral : Mint);
        if (wind.Touch is { } touch)
        {
            Txt(x, 618, $"首次接地    第 {touch.Tick} 步", 16, Sub);
            Txt(x, 645, $"横偏 {touch.X:F2} m    下沉 {touch.Sink:F2} m/s", 16, Snow);
        }
        else if (wind.Escape is { } escape)
        {
            Txt(x, 618, $"复飞决策    第 {escape.Tick} 步", 16, Sub);
            Txt(x, 645, $"当时横偏 {escape.X:F2} m", 16, Snow);
        }
        else
        {
            Txt(x, 618, $"初始横偏 {wind.Profile.OffsetM:F0} m     第 {wind.Tick} 步", 16, Sub);
            Txt(x, 645, "F  自动 / 手动     V  四倍速", 16, Snow);
        }
    }
}
