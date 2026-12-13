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
        string manual = f.Auto.Phase == Leg.Off ? " · 手动" : "";
        Txt(x, 187, wind.Profile.Name + manual, 20, Mint);
        Tile(left + 178, 158, 101, 40, new Color("23445a"), 7);
        Txt(left + 228, 184, wind.Traffic == null ? "J  进近交通" : "0  风况", 16, Snow, false, true);

        string direction = f.Wind.X > 0 ? "向右  →" : f.Wind.X < 0 ? "向左  ←" : "无风";
        if (wind.Traffic is { } traffic)
        {
            Txt(x, 226, $"横风  {f.Wind.X:+0.0;-0.0;0.0} m/s", 18, Coral);
            Tile(left + 178, 202, 101, 36, new Color("23445a"), 7);
            Txt(left + 228, 226, traffic.Group == null ? "U  多机" : "J  单机", 16, Snow, false, true);
            if (traffic.Group == null) TrafficPanel(wind, traffic, x, center);
            else MultiPanel(wind, traffic, x);
            return;
        }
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

    void TrafficPanel(WindRun wind, TrafficState traffic, float x, float center)
    {
        var plan = wind.Profile.Traffic!;
        if (PassView > .65f)
        {
            var player = cam.UnprojectPosition(new(f.Pos.X, f.Pos.Y, f.Pos.Z));
            var crossing = cam.UnprojectPosition(new((float)traffic.X, (float)plan.HeightM, (float)plan.ZM));
            float side = player.X < crossing.X ? -1 : 1;
            PassLabel(player, side, "本机", Mint);
            PassLabel(crossing, -side, "通勤机", Snow);
        }
        var nearest = traffic.Closest;
        bool unsafeGap = traffic.FirstLoss != null;
        Tile(x - 6, 244, 270, 178, Ink, 7);
        Txt(x + 6, 268, "▲ 本机", 15, Mint);
        Txt(x + 87, 268, $"通勤机   {plan.CrossingTick / (double)WindConfig.Hz:F2} s 过中线", 15, Snow);
        float dz = f.Pos.Z - (float)plan.ZM;
        float scale = Min(104 / Max(120, Max(Abs((float)traffic.X), Abs(f.Pos.X))), 100 / Max(1, Abs(dz)));
        var own = new Vector2(center + f.Pos.X * scale, 346 + dz * scale / 2);
        var other = new Vector2(center + (float)traffic.X * scale, 346 - dz * scale / 2);
        Line(x + 8, other.Y, x + 250, other.Y, new Color("55728b"), 1.5f);
        for (int i = 0; i < 10; i++) Line(center, 280 + i * 13, center, 287 + i * 13, new Color("65989b"));
        DrawLine(own, other, traffic.Conflict ? Coral : new Color("466f88"), 2, true);
        DrawCircle(other, 14, Ink);
        CommuterIcon(other, Sign((float)plan.SpeedXMps), Snow);
        float angle = Atan2(f.Nose.X, -f.Nose.Z);
        Vector2 Tip(float a, float b) => own + new Vector2(a, b).Rotated(angle);
        DrawColoredPolygon([Tip(0, -12), Tip(9, 9), Tip(0, 5), Tip(-9, 9)], Mint);

        Txt(x, 451, "本步净距  m", 16, Sub);
        Txt(x + 135, 451, "最小净距  m", 16, Sub);
        Txt(x, 482, $"{traffic.Step.Gap.Metres:F2}", 24, Snow, true);
        Txt(x + 135, 482, $"{nearest.Gap.Metres:F2}", 24, unsafeGap ? Danger : Mint, true);
        Txt(x, 515, $"{plan.LookaheadSeconds:F1} 秒内预计最小   {traffic.Forecast.Gap.Metres:F1} m", 17,
            traffic.Conflict ? Coral : Snow);
        Txt(x, 541, $"要求 ≥ {plan.RequiredClearanceM:F0} m     高差 {f.Pos.Y - plan.HeightM:+0.0;-0.0;0.0} m", 16, Sub);
        Line(x, 556, x + 258, 556, new Color("39566d"), 1);
        string stage = f.WindFinished ? f.WindOutcome : f.Auto.Label;
        if (traffic.ContactTick != null) stage = "接触通勤机";
        Txt(x, 586, stage, 20, unsafeGap ? Danger : f.Auto.Phase == Leg.Escape ? Coral : Mint);
        Txt(x + 178, 586, $"{wind.Tick} 步", 15, Sub);
        string info = traffic.FirstAlert is { } alert ? $"预警 {alert.Tick} 步" : "未发现冲突";
        if (wind.Escape?.TrafficId != null) info += $"   复飞 {wind.Escape.Tick} 步";
        if (wind.Touch != null) info += $"   接地 {wind.Touch.Tick} 步";
        Txt(x, 617, info, 16, traffic.FirstAlert != null ? Coral : Sub);
        string timing = traffic.FirstLoss is { } loss ? $"第 {loss.Tick} 步间隔不足" :
            $"最近交会    第 {nearest.Tick} 步";
        Txt(x, 645, wind.Tick == 0 ? "N  切换横穿时刻     V  四倍速" : timing, 16, Snow);
    }

    void PassLabel(Vector2 point, float side, string label, Color ink)
    {
        float x = Math.Clamp(point.X + side * 116, 415, W - 395);
        float y = Math.Clamp(point.Y - 30, replay >= 0 ? 189 : 110, H - 240);
        if (Abs(x - point.X) < 85) return;
        var end = new Vector2(x - side * 42, y);
        var start = point + (end - point).Normalized() * 32;
        DrawLine(start, end, Ink, 4, true);
        DrawLine(start, end, ink, 2, true);
        Tile(x - 42, y - 17, 84, 34, Navy, 7);
        Txt(x, y + 6, label, 17, ink, false, true);
    }
}
