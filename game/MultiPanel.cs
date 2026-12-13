using Godot;
using static System.MathF;
using P = Godot.Vector2;

namespace FlightLab;

public partial class Instruments
{
    static readonly Color TrafficBlue = new("85cfff");
    static Color TrackColor(string id) => id == "A" ? TrafficBlue : Coral;

    void MultiPanel(WindRun wind, TrafficState traffic, float x)
    {
        var plan = wind.Profile.Traffic!;
        var aircraft = traffic.Group!.Aircraft;
        Tile(x - 6, 246, 270, 187, Ink, 7);
        Txt(x + 5, 269, "▲ 本机", 15, Mint);
        Txt(x + 84, 269, "A 横穿", 15, TrafficBlue);
        Txt(x + 169, 269, "B 转弯", 15, Coral);
        float x0 = Min(f.Pos.X, (float)aircraft.Min(a => a.Pose.X)), x1 = Max(f.Pos.X, (float)aircraft.Max(a => a.Pose.X));
        float z0 = Min(f.Pos.Z, (float)aircraft.Min(a => a.Pose.Z)), z1 = Max(f.Pos.Z, (float)aircraft.Max(a => a.Pose.Z));
        float scale = Min(1.25f, Min(206 / Max(1, x1 - x0), 108 / Max(1, z1 - z0)));
        P Map(double px, double pz) => new(x + 129 + ((float)px - (x0 + x1) / 2) * scale,
            351 + ((float)pz - (z0 + z1) / 2) * scale);
        bool Inside(P p) => p.X > x + 2 && p.X < x + 256 && p.Y > 278 && p.Y < 426;
        float axis = Map(0, 0).X;
        if (axis > x && axis < x + 258)
            for (int i = 0; i < 11; i++) Line(axis, 281 + i * 13, axis, 288 + i * 13, new Color("426377"));
        for (int index = 0; index < aircraft.Count; index++)
        {
            var m = aircraft[index];
            var color = TrackColor(m.Id);
            P Route(int k)
            {
                if (index == 0) return Map(plan.XAt(k), plan.ZM);
                var point = plan.Turns![index - 1].At(k);
                return Map(point.X, point.Z);
            }
            var last = Route(wind.Tick);
            for (int i = 1; i <= 36; i++)
            {
                var next = Route(wind.Tick + i * plan.LookaheadTicks / 36);
                if (!Inside(next)) break;
                if (i % 2 == 1) DrawLine(last, next, color, 1.6f, true);
                last = next;
            }
        }
        var own = Map(f.Pos.X, f.Pos.Z);
        foreach (var m in aircraft)
        {
            var p = Map(m.Pose.X, m.Pose.Z);
            var color = TrackColor(m.Id);
            if (m.State.Conflict) DrawArc(p, 15, 0, Tau, 32, Danger, 2, true);
            DrawCircle(p, 12, Ink);
            DrawSetTransform(p, Atan2((float)m.Pose.Vz, (float)m.Pose.Vx));
            CommuterIcon(P.Zero, 1, color);
            DrawSetTransform(P.Zero);
            float labelY = p.Y + (m.Id == "A" && p.Y < 398 || p.Y < 298 ? 24 : -17);
            Txt(p.X, labelY, m.Id, 14, color, true, true);
        }
        float heading = Atan2(f.Nose.X, -f.Nose.Z);
        P Nose(float a, float b) => own + new P(a, b).Rotated(heading);
        DrawColoredPolygon([Nose(0, -11), Nose(8, 8), Nose(0, 4), Nose(-8, 8)], Mint);

        Txt(x, 457, "米", 15, Sub);
        Txt(x + 61, 457, "本步", 15, Sub, false, true);
        Txt(x + 138, 457, "预测", 15, Sub, false, true);
        Txt(x + 220, 457, "最小", 15, Sub, false, true);
        var rows = aircraft.Count == 2 ? aircraft : aircraft.OrderBy(m => m.State.Forecast.Gap.Metres).Take(2).ToArray();
        for (int i = 0; i < rows.Count; i++)
        {
            float y = 486 + i * 30;
            var a = rows[i];
            var s = a.State;
            Txt(x, y, a.Id, 20, TrackColor(a.Id), true);
            Txt(x + 61, y, $"{s.Step.Gap.Metres:F1}", 18, Snow, true, true);
            Txt(x + 138, y, $"{s.Forecast.Gap.Metres:F1}", 18, s.Conflict ? Danger : Sub, true, true);
            Txt(x + 220, y, $"{s.Closest.Gap.Metres:F2}", 18, s.FirstLoss != null ? Danger : Mint, true, true);
        }
        Txt(x, 544, $"预测 {plan.LookaheadSeconds:F1} 秒    要求 ≥ {plan.RequiredClearanceM:F0} m", 16, Sub);
        Line(x, 556, x + 258, 556, new Color("39566d"), 1);
        string state = f.WindFinished ? f.WindOutcome : f.Auto.Label;
        if (f.Auto.Active && wind.Avoid is { } turn)
            state = $"向{(turn.TargetX > 0 ? "右" : "左")}避让 {turn.TrafficId} 机";
        if (traffic.ContactTick != null) state = $"接触 {traffic.Step.Gap.ObjectId} 机";
        Txt(x, 586, state, 20, traffic.FirstLoss != null ? Danger : Mint);
        Txt(x + 175, 586, $"{wind.Tick} 步", 15, Sub);
        var info = wind.Escape is { } escape ? $"复飞 {escape.Tick} 步" : wind.Touch is { } touch ?
            $"接地 {touch.Tick} 步" : traffic.Conflict ? $"预计与 {traffic.Forecast.Gap.ObjectId} 机冲突" : "未发现冲突";
        if (wind.Avoid is { } avoid) info += $"    转向 {avoid.Tick} 步";
        Txt(x, 616, info, 16, traffic.FirstAlert != null ? Coral : Sub);
        Txt(x, 644, wind.Tick == 0 ? "N  切换样例    Enter  开始" :
            $"最近交会    {traffic.Closest.Gap.ObjectId} 机    第 {traffic.Closest.Tick} 步", 16, Snow);

        if (PassView <= .65f) return;
        var player = cam.UnprojectPosition(new(f.Pos.X, f.Pos.Y, f.Pos.Z));
        PassLabel(player, player.X > W / 2 ? 1 : -1, "本机", Mint);
        foreach (var m in aircraft)
        {
            var pos = cam.UnprojectPosition(new((float)m.Pose.X, (float)m.Pose.Height, (float)m.Pose.Z));
            PassLabel(pos, pos.X < player.X ? -1 : 1, $"{m.Id} 机", TrackColor(m.Id));
        }
    }
}
