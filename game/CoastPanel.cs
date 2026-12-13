using Godot;
using P = Godot.Vector2;
using static System.MathF;

namespace FlightLab;

public partial class Instruments
{
    static readonly Color Danger = new("ff896d");

    static string EventName(CoastEvent item) => item.Reason switch
    {
        nameof(CoastViolation.Contact) => "接触浮标",
        nameof(CoastViolation.InsufficientClearance) => "间隔不足",
        nameof(CoastViolation.MissedGate) => "漏门",
        nameof(CoastViolation.OutOfBounds) => "超出飞行范围",
        nameof(CoastViolation.UnstableFinish) => "末段未改平",
        nameof(CoastViolation.IncompleteWindow) => "恢复时间不足",
        nameof(CoastViolation.Timeout) => "超时",
        nameof(CoastViolation.SolverFault) => "求解失败",
        nameof(CoastViolation.FlightFailure) => "飞行故障",
        nameof(CoastViolation.Takeover) => "手动接管",
        "Finish" => "抵达终点",
        _ => item.Reason
    };

    string CoastInstruction(CoastJudge judge)
    {
        if (judge.Termination is { } end)
        {
            string outcome = judge.Passed ? "航路通过" : end.Reason == "Finish" ? "抵达终点 · 未通过" : EventName(end);
            return $"{outcome}    第 {end.Tick} 步     P  回看     R  重试";
        }
        if (judge.Tick == 0 && paused)
            return judge.CaseId == "S1" ? "Enter  开始直航    依次穿过 A、B、C，保持平飞" :
                $"Enter  开始绕行    穿过 A 后选一侧航门，净距至少 {judge.Config.RequiredClearance} m";
        if (judge.FirstViolation is { } error) return $"首次违规    {EventName(error)}    第 {error.Tick} 步     R  重试";
        if (judge.Geometry.NextGates.Count == 0)
            return $"保持平飞至终点    连续达标 {judge.StableTicks} / {judge.Config.FinishWindowTicks} 步";
        if (judge.CaseId == "S1") return "保持配平直航    V  四倍速     Esc  暂停";
        return judge.Geometry.NextGates.Count == 2 ? "轻点 Q / E 偏航    穿过任一侧门后回到中线" :
            $"保持高度 600 m    与浮标保持至少 {judge.Config.RequiredClearance} m 净距";
    }

    void CoastPanel(CoastJudge judge)
    {
        var geometry = judge.Geometry;
        var gates = geometry.NextGates;
        float left = W - 318, center = left + 147;
        bool done = judge.Termination != null;
        string action = replay >= 0 ? "操作回放" : done ? "R  重试" :
            paused ? judge.Tick == 0 ? "Enter  开始" : "Esc  继续" : "Esc  暂停";
        Tile(left, 102, 294, 566, Navy);
        Tile(left + 7, 109, 137, 39, replay < 0 && (paused || done) ? Mint : new Color("23445a"), 7);
        Tile(left + 150, 109, 137, 39, new Color("23445a"), 7);
        Txt(left + 75, 135, action, 17, replay < 0 && (paused || done) ? Ink : Snow, false, true);
        Txt(left + 219, 135, $"{(replay < 0 ? "N  " : "")}种子 {judge.Seed}", 16, Sub, false, true);

        string target = gates.Count == 0 ? "终点" : "航门 " + string.Join(" / ", gates.Select(g => g.Id));
        double distance = (gates.Count == 0 ? judge.Config.FinishS : gates[0].Center.S) + f.Pos.Z;
        Txt(left + 17, 182, $"{judge.CaseId}   {target}", 20, Mint);
        Txt(left + 231, 182, done ? judge.Passed ? "通过" : "未通过" : $"{distance:F0} m", 19,
            done && !judge.Passed ? Danger : Snow, false, true);
        CoastMap(judge, center);

        if (geometry.Solids.Count == 0)
        {
            Txt(left + 18, 522, "已过航门", 16, Sub);
            Txt(left + 156, 522, "连续平飞", 16, Sub);
            int cleared = geometry.Crossings.Count(c => c.GateId != null);
            Txt(left + 18, 554, $"{cleared} / {geometry.StageCount}", 24, Mint, true);
            Txt(left + 156, 554, $"{(float)judge.StableTicks / judge.Config.PhysicsHz:F1} s", 24, Mint, true);
        }
        else
        {
            Txt(left + 18, 522, "当前净距", 16, Sub);
            Txt(left + 156, 522, "最小净距", 16, Sub);
            void Gap(float x, CoastGap? gap)
            {
                string label = gap is { } g ? $"{g.Metres:F1} m" : "—";
                Txt(x, 554, label, 24, gap?.Violation != null ? Danger : Mint, true);
            }
            Gap(left + 18, judge.Nearest);
            Gap(left + 156, geometry.Closest);
        }
        Line(left + 17, 571, left + 277, 571, new Color("39566d"), 1);
        string passed = string.Join("  ›  ", geometry.Crossings.Select(c => c.GateId ?? "漏门"));
        Txt(left + 18, 602, passed == "" ? "等待穿过首门" : $"过门    {passed}", 17, Snow);
        if (judge.FirstViolation is { } first)
            Txt(left + 18, 640, $"首次违规   {EventName(first)}   ·   {first.Tick} 步", 16, Danger);
        else
        {
            double progress = Math.Min(judge.Config.FinishS, Max(0, -f.Pos.Z));
            Txt(left + 18, 640, $"航程    {progress:F0} / {judge.Config.FinishS:F0} m", 17, Sub);
        }

        if (done || view == 1) return;
        foreach (var gate in gates)
        {
            var p = new Vector3((float)gate.Center.X, (float)(gate.Center.H + geometry.GateRadius), -(float)gate.Center.S);
            if (cam.IsPositionBehind(p)) continue;
            var screen = cam.UnprojectPosition(p);
            if (screen.X < 398 || screen.X > W - 370 || screen.Y < (replay < 0 ? 133 : 211) || screen.Y > H - 206) continue;
            Tile(screen.X - 43, screen.Y - 43, 86, 30, Navy, 6);
            Txt(screen.X, screen.Y - 22, $"{gate.Id} {distance:F0}m", 16, Mint, true, true);
            Line(screen.X, screen.Y - 13, screen.X, screen.Y - 4, Mint);
        }
    }

    void CoastMap(CoastJudge judge, float center)
    {
        var geometry = judge.Geometry;
        const float top = 224, bottom = 464;
        float scaleX = 115 / (float)judge.Config.MaxAbsX;
        float scaleS = (bottom - top) / (float)judge.Config.FinishS;
        P Map(CoastPoint p) => new(center + Math.Clamp((float)p.X * scaleX, -115, 115),
            bottom - Math.Clamp((float)p.S * scaleS, 0, bottom - top));
        Tile(center - 133, 197, 266, 294, new Color("071b2a"), 8);
        var grid = new Color("1c394e");
        for (int i = -3; i <= 3; i++)
            Line(center + i * 38, top, center + i * 38, bottom, grid, 1);
        for (int i = 1; i <= 5; i++)
            Line(center - 115, top + i * 40, center + 115, top + i * 40, grid, 1);
        for (int i = 0; i < 23; i++)
            Line(center - 115 + i * 10, top, center - 110 + i * 10, top, Sub, 2);
        Txt(center - 114, top - 6, "终点", 13, Sub);
        Txt(center - 114, bottom + 10, "起点", 13, Sub);

        // The map exaggerates lateral offsets. All icons use the same projection.
        var start = new P(center, bottom);
        var finish = new P(center, top);
        var route = new Color("527489");
        var stages = geometry.Stages;
        DrawLine(start, Map(stages[0][0].Center), route, 2, true);
        for (int i = 1; i < stages.Count; i++)
            foreach (var source in stages[i - 1])
                foreach (var dest in stages[i])
                    DrawLine(Map(source.Center), Map(dest.Center), route, 2, true);
        DrawLine(Map(stages[^1][0].Center), finish, route, 2, true);
        foreach (var sphere in geometry.Solids)
        {
            var p = Map(sphere.Center);
            DrawCircle(p, (float)sphere.Radius * scaleX, new Color("f26338"), true, -1, true);
            Line(p.X - 9, p.Y, p.X + 9, p.Y, Snow, 3);
        }
        for (int i = 0; i < stages.Count; i++)
        {
            foreach (var gate in stages[i])
            {
                var p = Map(gate.Center);
                bool current = i == geometry.Crossings.Count && judge.Termination == null;
                bool passed = i < geometry.Crossings.Count && geometry.Crossings[i].GateId == gate.Id;
                Color color = current || passed ? Mint : Sub;
                DrawCircle(p, 12, current ? color : Ink, true, -1, true);
                DrawArc(p, 12, 0, Tau, 32, color, 1.6f, true);
                Txt(p.X, p.Y + 6, gate.Id, 18, current ? Ink : color, true, true);
            }
        }
        var plane = Map(CoastPoint.FromPosition(f.Pos));
        var heading = Atan2(f.Nose.X, -f.Nose.Z);
        P Tip(float x, float y) => plane + new P(x, y).Rotated(heading);
        DrawColoredPolygon([Tip(0, -12), Tip(9, 9), Tip(0, 5), Tip(-9, 9)], Coral);
        if (judge.FirstViolationPoint is not { } point) return;
        var mark = Map(point);
        DrawArc(mark, 15, 0, Tau, 40, Danger, 3, true);
        float side = mark.X > center ? -1 : 1;
        float row = mark.Y > bottom - 44 ? mark.Y - 35 : mark.Y + 35;
        DrawLine(mark + new P(11 * side, MathF.Sign(row - mark.Y) * 11), new(mark.X + 35 * side, row), Danger, 2, true);
        Tile(mark.X + 68 * side - 34, row - 13, 68, 26, Danger, 5);
        Txt(mark.X + 68 * side, row + 5, "首次违规", 14, Ink, false, true);
    }
}
