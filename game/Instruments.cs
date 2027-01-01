using Godot;
using static System.MathF;
using P = Godot.Vector2;
using V = Godot.Vector3;

namespace FlightLab;

public partial class Instruments : Control
{
    readonly Font font = new SystemFont { FontNames = ["Microsoft YaHei UI", "Microsoft YaHei", "SimHei"] };
    readonly Font digits = new SystemFont { FontNames = ["Consolas", "Segoe UI"], FontWeight = 700 };
    static readonly Color Snow = new("f6fbff"), Mint = new("69f6d9"), Coral = new("ffbc67"),
        Sub = new("b6ccdb"), Navy = new("0b2033ed"), Ink = new("081a29");
    static readonly string[] Labels = ["起飞", "降落", "着舰", "眼镜蛇", "直航", "绕浮标", "通勤机", "气球", "混合", "风况"];
    static readonly string[] Courses = ["S1", "S2", "S3", "S4", "S5"];
    const int TabWidth = 86;
    float TabsLeft => (W - Labels.Length * TabWidth) / 2;
    CoastJudge? course;
    Flight f = null!;
    Camera3D cam = null!;
    int view, replay, count;
    bool paused, slow, help;
    public Action<Lesson>? Selected;
    public Action? SelectWind, SelectTraffic, SelectMulti;
    public float PassView;
    public Action<string>? SelectCourse;
    public Action? NextSeed, CourseAction;
    public Action<Solver>? SwitchEngine;
    public string SolverMessage = "";
    public ExperimentStage? BrainStage;
    public bool BrainHistory;
    public LevelSuite? BrainSuite;
    string BrainLabel => BrainSuite == null ? "模拟数据" : shock != null ? "全脑 B2" : trained ? "全脑 B1" : FreePreset == null ? "全脑 A1" : "全脑自由试飞";
    public Action? Toggle, RunTests;
    public Action<int>? Review;
    bool fast, hasReport;
    Trials? suite;
    float W => GetViewportRect().Size.X;
    float H => GetViewportRect().Size.Y;
    public void Display(Flight current, Camera3D camera, int angle, bool hold, bool quarter, bool guide, int index,
        int total, bool x4, Trials? trials, bool saved, CoastJudge? coast)
    {
        course = coast;
        fast = x4; suite = trials; hasReport = saved;
        f = current; cam = camera; view = angle; paused = hold; slow = quarter; help = guide;
        replay = index; count = total;
        QueueRedraw();
    }
    public override void _Input(InputEvent e)
    {
        if (help || e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        if (BrainStage != null)
        {
            if (FreePreset != null && replay < 0 && click.Position.Y is >= 202 and <= 243)
                for (int i = 0; i < BrainTrial.Gains.Count; i++)
                    if (click.Position.X >= 40 + i * 59 && click.Position.X < 94 + i * 59)
                        SelectBrainGain?.Invoke(BrainTrial.Gains[i]);
            return;
        }
        if (f?.Weather?.Traffic != null && click.Position.Y is >= 202 and <= 238 &&
            click.Position.X >= W - 140 && click.Position.X <= W - 39)
        {
            if (f.Weather.Traffic.Group == null) SelectMulti?.Invoke(); else SelectTraffic?.Invoke();
            return;
        }
        if (f?.Weather != null && click.Position.Y is >= 158 and <= 198 &&
            click.Position.X >= W - 140 && click.Position.X <= W - 39)
        {
            if (f.Weather.Traffic == null) SelectTraffic?.Invoke(); else SelectWind?.Invoke();
            return;
        }
        if (click.Position.Y is >= 102 and <= 151 && click.Position.X is >= 24 and < 348)
        {
            SwitchEngine?.Invoke((Solver)((click.Position.X - 24) / 108)); return;
        }
        if (suite?.Finished == true && replay < 0 && Abs(click.Position.X - W / 2) < 320)
        {
            int row = (int)Floor((click.Position.Y - H / 2 + 151) / 55);
            if (row >= 0 && row < Trial.Plan.Length) { Review?.Invoke(row); return; }
        }
        if (click.Position.X >= W - 318 && click.Position.X <= W - 24 && click.Position.Y is >= 102 and <= 154)
        {
            if (course != null || f?.Weather != null)
            {
                if (click.Position.X < W - 170) CourseAction?.Invoke(); else NextSeed?.Invoke();
                return;
            }
            if (click.Position.X < W - 170) Toggle?.Invoke(); else RunTests?.Invoke();
        }
        if (click.Position.Y is >= 24 and <= 80)
        {
            int index = (int)Floor((click.Position.X - TabsLeft) / TabWidth);
            if (index is >= 0 and <= 3) Selected?.Invoke((Lesson)index);
            if (index >= 4 && index < 4 + Courses.Length) SelectCourse?.Invoke(Courses[index - 4]);
            if (index == Labels.Length - 1) SelectWind?.Invoke();
        }
    }
    // Tiles use a fixed palette and corner radii. Keep one native style per
    // combination instead of leaving every frame's resources to the finalizer.
    readonly Dictionary<(Color, int), StyleBoxFlat> tileStyles = new();

    public override void _ExitTree()
    {
        foreach (var style in tileStyles.Values) style.Dispose();
        tileStyles.Clear();
    }

    void Tile(float x, float y, float w, float h, Color color, int radius = 10)
    {
        if (!tileStyles.TryGetValue((color, radius), out var style))
        {
            style = new StyleBoxFlat { BgColor = color };
            style.SetCornerRadiusAll(radius);
            tileStyles.Add((color, radius), style);
        }
        DrawStyleBox(style, new Rect2(x, y, w, h));
    }
    void Txt(float x, float y, string s, int size, Color color, bool mono = false, bool center = false)
    {
        var face = mono ? digits : font;
        if (center) x -= face.GetStringSize(s, fontSize: size).X * .5f;
        DrawString(face, new P(x, y), s, fontSize: size, modulate: color);
    }
    void Line(float x, float y, float a, float b, Color c, float width = 2) => DrawLine(new(x, y), new(a, b), c, width, true);
    void Vector(P start, P end, Color color)
    {
        var d = (end - start).Normalized();
        foreach (var (ink, thickness) in new[] { (Ink, 6f), (color, 3f) })
        {
            DrawLine(start, end, ink, thickness, true);
            DrawLine(end, end - d.Rotated(.45f) * 16, ink, thickness, true);
            DrawLine(end, end - d.Rotated(-.45f) * 16, ink, thickness, true);
        }
    }
    string Instruction()
    {
        if (SolverMessage != "") return SolverMessage;
        if (BrainStage != null) return replay >= 0 ? BrainLabel + "    Enter  从此帧转为手动驾驶" :
            FreePreset != null ? "0–4  调增益     N  换初态     Esc  暂停     F  接管" :
            shock != null ? "N  换扰动     Esc  暂停     F  接管     P  回放" :
            trained ? "N  换初态     Esc  暂停     F  接管     P  回放" :
            "Esc  暂停 / 继续     F  接管     R  重置     P  回放";
        if (course != null) return CoastInstruction(course);
        if (f.Weather is { } wind)
        {
            if (f.WindFinished && replay < 0)
            {
                if (wind.Traffic != null)
                    return $"{(f.Failure != "" ? f.Failure : f.WindOutcome)}    K  最近交会    O  报告    R  重试";
                string outcome = f.Failure != "" ? f.Failure : f.Auto.Reason ?? f.WindOutcome;
                return $"{outcome}    P  回看    O  风况报告    R  重试";
            }
            if (wind.Traffic is { } traffic)
            {
                if (traffic.Group != null)
                {
                    if (wind.Tick == 0 && paused && replay < 0) return "Enter  开始进近    N  换场景    F  自动 / 手动";
                    if (traffic.FirstLoss is { } loss) return $"与 {loss.Gap.ObjectId} 机间隔不足";
                    if (f.Auto.Active && wind.Avoid is { } avoid)
                        return $"复飞中    向{(avoid.TargetX < 0 ? "左" : "右")}转避让 {avoid.TrafficId} 机" +
                            (replay < 0 ? "    F  手动接管" : "");
                    if (f.Auto.Phase == Leg.Escape) return $"避让 {wind.Escape?.TrafficId} 机    已中止着陆，正在复飞";
                    if (traffic.Conflict) return $"预计与 {traffic.Forecast.Gap.ObjectId} 机间隔不足";
                    if (f.Auto.Phase == Leg.Final) return "自动进近    A 机横穿    B 机转弯";
                }
                if (wind.Tick == 0 && paused && replay < 0) return "Enter  开始进近    N  换横穿时刻    F  自动 / 手动";
                if (traffic.FirstLoss != null) return "与通勤机间隔不足    观察右侧净距";
                if (f.Auto.Phase == Leg.Escape && wind.Escape?.TrafficId != null) return "通勤机横穿    已中止着陆，正在复飞";
                if (traffic.Conflict && !f.Ground) return "预计间隔不足    注意通勤机横穿";
                if (f.Auto.Phase == Leg.Final) return "自动进近    观察通勤机与本机的净距";
            }
            if (wind.Tick == 0 && paused && replay < 0)
                return "Enter  开始进近    N  切换风况    F  切换自动 / 手动";
            if (f.Auto.Phase == Leg.Escape) return "中止着陆    增加推力，建立正爬升率";
            if (f.Auto.Phase == Leg.Final) return "自动进近    观察横风与中线偏差    F  手动接管";
        }
        if (suite?.Finished == true && replay < 0) return hasReport ? "O  打开试飞报告     F6  重新试飞     数字键选择场景" : "报告写入失败，请检查 reports 目录";
        if (f.Failure != "") return f.Failure + "    R  重试";
        if (f.Auto.Phase == Leg.Failed) return $"{f.Auto.Reason}    R  重试";
        if (f.Landed) return $"停稳   ·   {f.Score} 分     接地下沉率 {f.Sink:F1} m/s     P  回看";
        if (f.Auto.Phase == Leg.Complete) return f.GoAround ? "自动复飞完成    P  回看    F  接管" : $"恢复平飞    峰值迎角 {f.Peak / Flight.Rad:F1}°    P  回看";
        if (f.Auto.Active) return f.Auto.Phase switch
        {
            Leg.Entry => "稳定进入    白色为机头，青色为空速",
            Leg.Pull => "快速抬头    观察机头与速度方向分离",
            Leg.Recover => "机头回落    空速箭头缩短，飞机仍在前进",
            Leg.Level => "恢复平飞    检查迎角与升降速度，稳定保持 3 秒",
            Leg.Roll => "加速滑跑    空速达到 60 m/s 后抬头",
            Leg.Climb => "爬升收轮    正在建立绕场航线",
            Leg.TurnOut or Leg.TurnIn => "沿弧线右转    增加升力以保持高度",
            Leg.Escape => f.HookFault ? "着舰钩故障    中止进近，增加推力复飞" : "进近条件不足    中止着陆并复飞",
            Leg.Final when f.HookFault => "着舰钩故障试验    接近复飞决策点",
            Leg.Final when f.Wind.X != 0 => $"侧风 {f.Wind.X:F0} m/s    修正偏航，跟踪跑道中线",
            Leg.Final => f.Hook ? "对准移动甲板    跟踪相对位置" : "对正跑道    沿下滑线下降",
            Leg.Flare => "拉平    减小接地下沉率",
            Leg.Stop => f.Captured ? "已挂索    观察相对甲板速度" : "收油门并制动    等待停稳",
            _ => "保持高度和航向    V  切换四倍速    F  手动接管"
        };
        if (f.Mode == Lesson.Cobra) return "手动驾驶    S / W 调整俯仰    R  重看特技";
        if (f.GoAround && !f.Ground) return "复飞完成    可以继续飞行，或按 R 重返进近";
        if (f.Captured) return "已挂索    收小油门，观察相对甲板速度";
        if (f.Mode == Lesson.Deck && f.Ground) return "未挂索    Shift 加速 + S 抬头复飞";
        if (f.Missed) return "未挂索    Shift 加速 + S 抬头复飞，或 R 重试";
        if (f.Ground && f.Airborne) return "接地    按住 Ctrl 收油门和空格刹车";
        if (f.Mode == Lesson.Deck) return !f.Gear ? "按 G 放下起落架" : f.Hook ? "甲板进近    保持航向，等待接地挂索" : "按 H 放下着舰钩";
        if (f.Mode == Lesson.Approach) return !f.Gear ? "按 G 放下起落架" : f.Clearance < 5 ? "轻点 S 拉平，接地后按空格刹车" : "保持进近    观察下沉率与跑道中线";
        if (f.Takeoff) return "起飞完成    A / D 转弯，按 2 练习进近";
        if (f.Ground && f.Speed < 60) return "按住 Shift 加速    空速到 60 m/s 后拉杆";
        if (f.Clearance < 10) return "按住 S 抬头    保持机翼平稳";
        if (f.Gear) return "按 G 收轮    爬升至 40 米以上";
        return "保持爬升 3 秒    松开 S，轻点 W 调整";
    }
    void PilotPanel()
    {
        float left = W - 318;
        if (BrainStage is { } stage)
        {
            Tile(left, 102, 294, 182, Navy);
            string label = stage switch
            {
                ExperimentStage.Loading => "连接中", ExperimentStage.Waiting => "等待动作",
                ExperimentStage.Closing => "结束中", ExperimentStage.Complete => "已结束",
                ExperimentStage.Fault => "已中止", _ => "外部控制"
            };
            Txt(left + 18, 136, "模拟数据   /   反馈控制", 20, Coral);
            Txt(left + 18, 169, replay >= 0 ? "回放" : label, 18, Mint);
            int k = replay >= 0 ? replay : count - 1;
            Txt(left + 18, 200, $"物理步  {k}    控制窗  {(k + 5) / 6}", 16, Snow);
            Txt(left + 18, 231, $"俯仰 {f.Input.Pitch,6:F3}     滚转 {f.Input.Roll,6:F3}", 16, Snow);
            Txt(left + 18, 262, $"偏航 {f.Input.Yaw,6:F3}     推力 {f.Input.Thrust,6:F3}", 16, Snow);
            return;
        }
        bool engaged = f.Auto.Phase != Leg.Off;
        bool running = suite is { Finished: false };
        bool map = engaged && f.Mode == Lesson.Runway;
        Tile(left, 102, 294, engaged ? (map ? 405 : 277) : 102, Navy);
        Tile(left + 7, 109, 137, 39, engaged ? Mint : new Color("23445a"), 7);
        Tile(left + 150, 109, 137, 39, running ? Coral : new Color("23445a"), 7);
        Txt(left + 75, 135, replay >= 0 ? "操作回放" : f.End || suite?.Finished == true ? "F  自动重飞" : engaged ? "F  手动接管" : "F  自动驾驶", 17, engaged ? Ink : Snow, false, true);
        Txt(left + 219, 135, running ? "F6  退出试飞" : "F6  全套试飞", 17, running ? Ink : Snow, false, true);
        if (!engaged)
        {
            Txt(left + 19, 184, hasReport ? "O  打开最近试飞报告" : "自动驾驶可随时用操纵键接管", 17, Sub);
            return;
        }
        string title = f.Mode == Lesson.Runway ? "自动绕场" : f.Mode == Lesson.Cobra ? "特技试飞" : "自动驾驶";
        if (suite != null && replay < 0)
        {
            int index = Math.Clamp(suite.Results.Count - (f.Auto.Done || f.End ? 1 : 0), 0, Trial.Plan.Length - 1);
            title = $"{index + 1} / {Trial.Plan.Length}    {Trial.Plan[index].Name}";
        }
        Txt(left + 18, 181, title, 17, Sub);
        Txt(left + 18, 218, f.Auto.Label, 24, Mint);
        Txt(left + 18, 249, $"目标空速   {f.Auto.TargetSpeed:F0} m/s", 17, Snow);
        Txt(left + 18, 277, f.Mode == Lesson.Cobra ? $"峰值迎角   {f.Peak / Flight.Rad:F1}°" : $"横向偏差   {f.Auto.Offset:F1} m", 17, Snow);
        var inputs = f.Auto.Command;
        void Bar(int row, string label, float value)
        {
            float y = 302 + 27 * row;
            Txt(left + 18, y + 6, label, 16, Sub);
            Line(left + 82, y, left + 270, y, new Color("335066"), 5);
            Line(left + 176, y - 6, left + 176, y + 6, Sub, 1);
            DrawCircle(new(left + 176 + value * 92, y), 5, Coral);
        }
        Bar(0, "俯仰", inputs.Pitch); Bar(1, "滚转", inputs.Roll); Bar(2, "偏航", inputs.Yaw);
        if (!map) return;
        Line(left + 17, 377, left + 276, 377, new Color("335066"), 1);
        P Map(float x, float z) => new(left + 147 + (z - 1275) * .042f, 443 - (x - 700) * .042f);
        var previous = Map(0, Pilot.Near);
        void Path(float x, float z)
        {
            var next = Map(x, z); DrawLine(previous, next, Sub, 2, true); previous = next;
        }
        Path(0, Pilot.Far);
        for (int i = 0; i <= 24; i++) Path(Pilot.Radius * (1 - Cos(i * PI / 24)), Pilot.Far - Pilot.Radius * Sin(i * PI / 24));
        Path(2 * Pilot.Radius, Pilot.Near);
        for (int i = 0; i <= 24; i++) Path(Pilot.Radius * (1 + Cos(i * PI / 24)), Pilot.Near + Pilot.Radius * Sin(i * PI / 24));
        DrawLine(Map(0, -1550), Map(0, 1150), Mint, 5);
        var dot = Map(f.Pos.X, f.Pos.Z).Clamp(new P(left + 10, 386), new P(left + 284, 495));
        DrawCircle(dot, 8, Ink); DrawCircle(dot, 6, Coral);
        Txt(left + 147, 449, "绕场航线", 16, Sub, false, true);
    }
    void Summary()
    {
        if (suite?.Finished != true || replay >= 0) return;
        float x = W / 2, y = H / 2 - 224;
        Tile(x - 350, y, 700, 393, Navy, 15);
        Txt(x - 316, y + 52, $"试飞结果    {suite.Passed} / {Trial.Plan.Length} 通过", 27, Mint);
        int i = 0;
        foreach (var r in suite.Results)
        {
            float row = y + 104 + 55 * i++;
            Line(x - 316, row - 31, x + 316, row - 31, new Color("38516a"), 1);
            Txt(x - 316, row, r.Name, 19, Snow);
            Txt(x - 106, row, $"{r.Samples[^1].Time:F1}s", 17, Sub, true);
            Txt(x - 15, row, r.Problem ?? r.Metric, 18, r.Problem == null ? Sub : Coral);
            Txt(x + 268, row, r.Problem == null ? "通过" : "失败", 18, r.Problem == null ? Mint : Coral);
        }
        Txt(x - 316, y + 373, "点击任一行回看完整试飞    P  返回结果    Enter  从回放接管", 17, Mint);
    }
    void SolverPanel()
    {
        Tile(24, 102, 324, 53, Navy);
        string[] names = ["F2 原生", "F3 Chrono", "F4 对比"];
        for (int i = 0; i < 3; i++)
        {
            bool selected = i == (int)f.Engine;
            bool locked = suite != null || replay >= 0 || BrainStage != null || CoastEngaged;
            if (selected) Tile(29 + i * 108, 107, 98, 43, Mint, 7);
            Txt(78 + i * 108, 135, names[i], 16, selected ? Ink : locked ? Sub : Snow, false, true);
        }
        if (f.Engine == Solver.Native) return;
        float y = view == 1 ? 292 : f.Mode is Lesson.Approach or Lesson.Deck ? 265 : 168;
        Tile(24, y, 324, f.Reference == null ? 76 : 222, Navy);
        Txt(41, y + 28, "Chrono   /   轮组接触", 17, Mint);
        Txt(310, y + 28, $"{f.Contacts}/3", 17, Snow, true, true);
        Txt(41, y + 56, "悬挂压缩  mm", 16, Sub);
        Txt(176, y + 56, $"{f.Travel.X * 1000,3:F0}  {f.Travel.Y * 1000,3:F0}  {f.Travel.Z * 1000,3:F0}", 16, Snow, true);
        if (f.Reference is not { } n) return;
        Line(41, y + 72, 330, y + 72, new Color("355164"), 1);
        Txt(41, y + 100, "同输入", 16, Sub);
        Txt(188, y + 100, "Chrono", 17, Mint, true, true);
        Txt(288, y + 100, "原生", 16, Coral, false, true);
        void Row(int index, string label, float a, float b)
        {
            float baseline = y + 129 + index * 27;
            Txt(41, baseline, label, 16, Sub);
            Txt(188, baseline, $"{a:F1}", 18, Snow, true, true);
            Txt(288, baseline, $"{b:F1}", 18, Snow, true, true);
        }
        Row(0, "高度  m", f.Pos.Y, n.Pos.Y);
        Row(1, "空速  m/s", f.Speed, n.Speed);
        string result = n.End ? (n.Landed ? "原生已停稳" : "原生已结束") : "位置差";
        Txt(41, y + 199, $"{result}    {(f.Pos - n.Pos).Length():F2} m", 17, Coral);
        if (course?.Geometry.ReferenceContact is { } hit)
        {
            Tile(24, y + 230, 324, 43, Navy);
            Txt(41, y + 258, $"参考机接触{BodyName(course, hit.ObjectId)} · 第 {hit.Tick} 步", 16, Coral);
        }
        if (f.Weather?.Traffic is { ReferenceClosest: { } min } traffic)
        {
            Tile(24, y + 230, 324, 43, Navy);
            string diagnosis = traffic.ReferenceContactTick is { } at ? $"参考机接触通勤机 · 第 {at} 步" :
                $"参考机最小净距    {min.Gap.Metres:F2} m";
            Txt(41, y + 258, diagnosis, 16, traffic.ReferenceContactTick == null ? Sub : Coral);
        }
    }
    public override void _Draw()
    {
        if (f == null) return;
        float x = W / 2;
        Tile(24, 24, 240, 56, Navy);
        Line(45, 57, 62, 38, Mint, 5); Line(62, 38, 76, 58, Mint, 5); Line(62, 50, 62, 66, Mint, 4);
        Txt(92, 61, "FLIGHTLAB", 29, Snow, true);
        Tile(TabsLeft, 24, TabWidth * Labels.Length, 56, Navy);
        int selected = BrainStage != null ? -1 : f.Weather != null ? Labels.Length - 1 :
            course == null ? (int)f.Mode : 4 + Array.IndexOf(Courses, course.CaseId);
        if (BrainStage != null)
            Txt(W / 2, 59, trained ? $"FlyBrain    /    {BrainLabel}    ·    {b1Case}    ·    {traceEngine}" :
                FreePreset == null ? "FlyBrain    /    " + BrainLabel + "    ·    平飞恢复    +20 m    ·    Native" :
                $"FlyBrain    /    自由试飞    ·    {FreePreset.Name}    ·    Native    ·    不计分", 20, Snow, false, true);
        else DrawLessonTabs(selected);
        Tile(W - 255, 24, 231, 56, Navy);
        string status = replay >= 0 ? "回放" : course?.Termination != null || f.WindFinished ? "结束" :
            (course?.Tick == 0 || f.Weather?.Tick == 0) && paused ? "预览" :
            paused ? "暂停" : slow ? "0.25×" : fast ? "4.0×" : BrainStage != null || CoastEngaged ? "同步" : "1.0×";
        void DrawLessonTabs(int selected)
        {
            for (int i = 0; i < Labels.Length; i++)
            {
                float pos = TabsLeft + TabWidth * i;
                bool active = i == selected;
                if (active) Tile(pos + 4, 28, TabWidth - 8, 48, Mint, 7);
                Txt(pos + 9, 59, $"{(i + 1) % 10}", 20, active ? Ink : Mint, true);
                Txt(pos + 27, 59, Labels[i], 16, active ? Ink : Snow);
            }
        }
        Txt(W - 236, 59, status, 19, Coral);
        int seconds = BrainStage != null ? (replay >= 0 ? replay : count - 1) / 120 :
            course != null ? course.Tick / course.Config.PhysicsHz :
            f.Weather != null ? f.Weather.Tick / WindConfig.Hz : (int)f.Time;
        Txt(W - 151, 59, $"{seconds / 60:00}:{seconds % 60:00}", 22, Snow, true);
        Txt(W - 77, 59, "TAB", 17, Sub, true);
        if (view == 1)
        {
            var start = cam.UnprojectPosition(new(f.Pos.X, f.Pos.Y, f.Pos.Z));
            P Project(System.Numerics.Vector3 d) => cam.UnprojectPosition(new(f.Pos.X + d.X, f.Pos.Y + d.Y, f.Pos.Z + d.Z));
            Vector(start, Project(f.Nose * 10), Snow);
            if (f.Speed > 1) Vector(start, Project(f.Air * .12f), Mint);
            if (BrainStage == null || BrainSuite == null)
            {
                Tile(24, 168, 324, 107, Navy);
                Txt(43, 202, f.Mode == Lesson.Cobra ? "辅助演示  /  侧视" : "机头与空速  /  侧视", 19, Coral);
                Txt(43, 239, $"迎角    {f.Alpha / Flight.Rad,5:F1}°", 26, Snow);
                DrawLine(new(43, 256), new(43 + Min(270, Abs(f.Alpha) * 126), 256), Mint, 4);
            }
        }
        else if (course?.Termination == null && !f.WindFinished && PassView == 0)
        {
            float mid = cam.UnprojectPosition(new V(f.Pos.X, f.Pos.Y, f.Pos.Z) + new V(f.Nose.X, f.Nose.Y, f.Nose.Z) * 600).Y;
            if (mid > 90 && mid < H - 218)
            {
                for (int s = -1; s <= 1; s += 2)
                {
                    Line(x + 16 * s, mid, x + 43 * s, mid, Ink, 5);
                    Line(x + 16 * s, mid, x + 43 * s, mid, Snow);
                }
                DrawCircle(new(x, mid), 4, Ink); DrawCircle(new(x, mid), 2, Snow);
            }
            if (f.Speed > 5)
            {
                var point = new V(f.Pos.X, f.Pos.Y, f.Pos.Z) + new V(f.Air.X, f.Air.Y, f.Air.Z).Normalized() * 300;
                if (!cam.IsPositionBehind(point))
                {
                    var p = cam.UnprojectPosition(point);
                    if (p.Y > 100 && p.Y < H - 218)
                    {
                        DrawArc(p, 10, 0, Tau, 32, Ink, 5, true); DrawArc(p, 10, 0, Tau, 32, Mint, 2, true);
                        Line(p.X - 23, p.Y, p.X - 10, p.Y, Mint); Line(p.X + 10, p.Y, p.X + 23, p.Y, Mint);
                    }
                }
            }
        }
        if (view != 1 && f.Mode is Lesson.Deck or Lesson.Approach)
        {
            Tile(24, 168, 324, 82, Navy);
            Txt(43, 201, f.Mode == Lesson.Deck ? "距甲板基准面" : "机轮距地面", 17, Sub);
            float height = Abs(f.ApproachHeight) < .05f ? 0 : f.ApproachHeight;
            Txt(43, 231, $"{height:F1} m", 22, Mint, true);
            if (f.Mode == Lesson.Deck) Txt(192, 231, f.Hook ? "钩已放下" : "钩已收起", 17, f.Hook ? Snow : Coral);
        }
        Tile(24, H - 207, 240, 70, Navy);
        Txt(43, H - 177, "起落架   " + (f.Gear ? "放下" : "收起"), 17, Snow);
        Txt(43, H - 150, f.Mode == Lesson.Deck ? $"相对舰速  {(f.Vel - f.Ship.At(f.Pos)).Length():F1} m/s" : $"油门   {f.Throttle * 100:F0} %", 17, Mint);
        Tile(x - 355, H - 207, 710, 70, Navy);
        Txt(x, H - 163, Instruction(), 22, f.Failure != "" ? Coral : Snow, false, true);
        Tile(W - 264, H - 207, 240, 70, Navy);
        Txt(W - 242, H - 177, "C  视角      R  重试", 17, Snow);
        Txt(W - 242, H - 150, "P  回放      Tab  帮助", 17, Sub);
        Tile(24, H - 126, W - 48, 103, Navy);
        float span = (W - 48) / 6;
        string[] title = ["空速   m/s", "高度   m", "升降   m/s", "迎角   °", "倾斜   °", "航向   °"];
        float[] data = [f.Speed,f.Pos.Y,f.Vel.Y,f.Alpha/Flight.Rad,f.Bank/Flight.Rad,
            Round(Atan2(f.Nose.X,-f.Nose.Z)/Flight.Rad+360)%360];
        for (int i = 0; i < 6; i++)
        {
            float left = 24 + span * i;
            if (i > 0) Line(left, H - 104, left, H - 45, new Color("365061"), 1);
            Txt(left + 28, H - 92, title[i], 17, Sub);
            bool hideAlpha = i == 3 && (f.Speed < 1 || (f.Ground && f.GroundSpeed < 1));
            string number = hideAlpha ? "--" : (Abs(data[i]) < .05f ? 0 : data[i]).ToString(i is 1 or 5 ? "F0" : "F1");
            if (f.Mode == Lesson.Cobra && f.Nose.Z >= -.05f && i >= 4) number = "--";
            Txt(left + 28, H - 49, number, 37, i == 3 && !hideAlpha && Abs(data[i]) > 15 ? Coral : Mint, true);
        }
        if (BrainStage is { } brainStage && BrainSuite != null) DrawBrain(brainStage);
        else
        {
            SolverPanel();
            if (course != null) CoastPanel(course);
            else if (f.Weather is { } wind) WindPanel(wind);
            else PilotPanel();
        }
        Summary();
        if (replay >= 0)
        {
            Tile(x - 355, 100, 710, 62, Navy);
            Txt(x, 131, (BrainHistory ? BrainLabel + "    " : "") + "← →  逐帧     Shift + 方向键  跳秒     Enter  接管     P  返回", 18, Snow, false, true);
            Line(x - 330, 147, x - 330 + 660 * replay / Max(1, count - 1), 147, Mint, 4);
        }
        if (paused && !help && course == null && f.Weather == null &&
            BrainStage is not (ExperimentStage.Fault or ExperimentStage.Complete))
        {
            Tile(x - 122, 180, 244, 49, Navy);
            Txt(x, 211, "已暂停    Esc  继续", 19, Snow, false, true);
        }
        if (help)
        {
            DrawRect(new(0, 0, W, H), new Color("07101b88"));
            Tile(x - 363, H / 2 - 254, 726, 508, Navy, 16);
            if (BrainStage != null)
            {
                Txt(x - 318, H / 2 - 193, BrainLabel + (FreePreset == null ? "    /    平飞恢复" : "    /    不计分"), 29, Mint);
                string[] keys = FreePreset != null ? [
                    "0  切断操纵输出，保留放电。1 / 2 / 3 / 4  选择 1 / 4 / 8 / 16 倍。",
                    "点击左侧倍率也可切换。新倍率从下一次请求生效。",
                    "青线为实际操纵，橙线为原始读出。零输入对照从初态独立推进。",
                    "N   换初态重开      R   同初态重试      Esc   暂停或继续",
                    "P   回放或返回      ← / →   逐帧      Enter   从选中帧接管",
                    "F   接管      操纵键也会结束外部控制      C   切换视角",
                    "每轮 30 秒，固定网络未经训练。高增益可能失控。Tab   返回"] : [
                    shock != null ? "B2 使用平滑读出。两机在同一时刻受到相同扰动。" :
                    trained ? "B1 每 50 ms 按放电计数操纵。右侧显示各轴活跃读出单元数。" :
                    BrainSuite != null ? "CPU 全脑模型每 50 ms 输出四轴动作。固定映射，未经训练。" :
                        "外部脚本读取飞机状态，返回四轴动作。没有神经信号。",
                    trained ? "N   切换 8 种扰动      R   同初态重置      Esc   暂停或继续" :
                        "Esc   暂停或继续       R   从初始高度 620 m 重置",
                    "P   回放最近 10 秒       ← / →   逐帧查看",
                    "Enter   从回放帧转为手动驾驶",
                    "F   接管      操纵键也会立即结束外部控制",
                    "接管后可切换场景、求解器或开始 F6 试飞。",
                    "C   切换视角       M   静音       Tab   返回"];
                for (int i = 0; i < keys.Length; i++) Txt(x - 318, H / 2 - 126 + i * 51, keys[i], 20, Snow);
                return;
            }
            if (course != null && CoastDriver != "")
            {
                Txt(x - 318, H / 2 - 193, $"海岸驾驶    /    {CoastDriver}", 29, Mint);
                string[] shortcuts = [
                    "Enter   开始或暂停      Esc   暂停或继续      C   切换视角",
                    "5 – 9   选择航路      N   换种子      R   同一布局重新开始",
                    "F   转为手动驾驶，试飞中按操纵键也会接管。",
                    "P   回放或返回      ← / →   逐帧      Shift + 方向键   跳秒",
                    "Enter   从回放帧接管，舍弃后续轨迹。手动分支不计分。",
                    "外部驾驶期间锁定求解器和 F6，接管后可切换。",
                    "1 – 4   返回教学      Tab   关闭帮助"];
                for (int i = 0; i < shortcuts.Length; i++) Txt(x - 318, H / 2 - 126 + i * 51, shortcuts[i], 20, Snow);
                return;
            }
            Txt(x - 318, H / 2 - 193, "飞行操作", 29, Mint);
            string[] hints = ["Shift / Ctrl     增减油门      空格   轮刹","S / W    抬头与低头         A / D    左右滚转",
                "Q / E    左右偏航              G   起落架       H   着舰钩","1 – 4    教学场景               C   追尾 / 侧视 / 第一人称",
                "Esc   暂停     T   慢放     R   重试     M   静音","P   回放最近 10 秒       ← →   逐帧       Enter   从此接管",
                "5–9 海岸    0 风况    J 横穿    U 多机    N 换种子    K 最近交会",
                "F2 原生   F3 Chrono   F4 对比      O 报告      Tab 返回"];
            for (int i = 0; i < hints.Length; i++) Txt(x - 318, H / 2 - 141 + i * 44, hints[i], 20, i == 7 ? Coral : Snow);
            Txt(x - 318, H / 2 + 211, "F  教学自动驾驶 / 接管     V  四倍速     F6  开始 / 退出全套试飞", 20, Snow);
        }
    }
}
