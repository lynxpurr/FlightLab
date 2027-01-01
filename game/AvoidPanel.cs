using Godot;

namespace FlightLab;

public partial class AvoidViewer
{
    static readonly Color Aqua = new("66f5e1"), Amber = new("ffc47a"), White = new("f4fbff"),
        Dim = new("b4cddd"), Dark = new("081b2cfa"), Card = new("0c2438f5");

    string EyeStatus(EyeImage? eye, EyeReading? reading)
    {
        if (Window <= 0) return "等待首帧";
        if (mode == ViewMode.Blind) return "输入已遮蔽";
        if (Layout.Radius == 0) return "空场，无目标";
        if (eye == null)
        {
            var pixels = flight.Inputs[Window].Pixels!;
            return pixels.Left == null && pixels.Right == null &&
                flight.Inputs.Take(Window).Any(i => i.Pixels?.Left != null || i.Pixels?.Right != null)
                ? "目标已离开视野" : "此眼不可见";
        }
        if (mode == ViewMode.Image) return "单帧 · 不使用位移";
        if (reading?.EdgeX is double dx) return $"边缘水平 {dx:0.#} px · 垂直缺测";
        return reading?.Flow is PixelShift shift ? $"位移  ({shift.X}, {shift.Y}) px" : "位移缺测";
    }

    void DrawPanel()
    {
        var size = GetViewport().GetVisibleRect().Size;
        float w = size.X, h = size.Y, mid = w / 2;
        var frame = Frame;
        var input = Window < 0 ? null : flight.Inputs[Window];
        var decision = Window < 0 || Window >= flight.Decisions.Count ? null : flight.Decisions[Window];
        string situation = Layout.Name switch
        {
            "Post" => "单障碍", "Empty" => "空场", "Offset" => "错位障碍",
            "Crossing" => "横穿交通", _ => "迎面交通"
        };
        string vision = mode switch { ViewMode.Blind => "遮蔽", ViewMode.Image => "单帧", _ => "完整视觉" };
        string coding = variant switch { VisualVariant.Rim => "双边缘", VisualVariant.Wide => "宽方向", _ => "原版" };
        string status = error != "" ? "运行失败" : !flight.Ready ? "正在加载" :
            review >= 0 ? "逐步回看" : !flight.Paused && flight.Waiting ? "等待读出" :
            flight.End switch
            {
                OpenEnd.Contact => "接触终止", OpenEnd.Complete => "试飞完成", OpenEnd.Boundary => "飞出边界",
                _ => !flight.Paused ? "飞行中" : Tick == 0 ? "等待开始" : "已暂停"
            };
        void Box(float x, float y, float width, float height, Color color) =>
            panel.DrawRect(new Rect2(x, y, width, height), color);
        void Text(float x, float y, string text, int font, Color color, bool digits = false, bool center = false) =>
            panel.Text(x, y, text, font, color, digits, center);

        void Eye(float x, string side, EyeImage? eye, EyeReading? reading)
        {
            const int scale = 4, width = VisualSensor.Width * scale, height = VisualSensor.Height * scale;
            Box(x, 96, width + 24, height + 68, Card);
            Text(x + 15, 129, side, 20, Aqua);
            Text(x + 149, 129, EyeStatus(eye, reading), 17, eye == null ? Amber : White);
            // Integer nearest-neighbour magnification. Keep labels out of the raster.
            Box(x + 12, 149, width, height, Colors.Black);
            if (eye == null) return;
            for (int i = 0; i < eye.Gray.Length; i++)
            {
                if (eye.Gray[i] == 0) continue;
                float level = eye.Gray[i] / 255f;
                Box(x + 12 + (eye.X + i % eye.Width) * scale, 149 + (eye.Y + i / eye.Width) * scale,
                    scale, scale, new(level, level, level));
            }
        }

        Box(0, 0, w, 76, Dark);
        Text(28, 47, "FLYBRAIN", 29, Aqua, true);
        Text(181, 46, "AF-04   /   单机双眼", 21, White);
        Text(mid, 46, $"{(Neural ? "神经计数" : "规则教师")}    ·    {situation}  {(heading > 0 ? "原向" : "镜像")}    ·    {vision}    ·    {coding}", 20, White, center: true);
        Text(w - 310, 46, status, 20, error != "" || flight.End == OpenEnd.Contact ? Amber : Aqua);
        Text(w - 190, 46, $"步  {Tick} / {AvoidLayout.Steps}", 18, Dim);
        Box(mid - 232, 96, 464, 48, Card);
        string gap = frame.Gap is {} g ? $"净距  {g.Metres:F2} m" : "净距  —";
        Text(mid, 127, $"旁观镜头   /   不参与驾驶      ·      {gap}", 17, White, center: true);

        if (show)
        {
            Eye(24, "左眼  L", input?.Pixels?.Left, input?.Delivered?.Left);
            Eye(w - 432, "右眼  R", input?.Pixels?.Right, input?.Delivered?.Right);
            Box(mid - 232, 150, 464, 72, Dark);
            string sample = input?.Pixels?.Tick.ToString() ?? "—";
            string delivery = input?.Request.Tick.ToString() ?? "—";
            Text(mid, 178, $"双眼  96 × 64    /    采样步  {sample}    →    送达步  {delivery}", 18, White, center: true);
            Text(mid, 207, "每 6 步一窗    ·    延迟 50 ms    ·    画面放大 4 倍", 16, Dim, center: true);
            Box(24, h - 260, w - 48, 138, Dark);
            Text(46, h - 227, (Neural ? "冻结 AF-02" : "教师读取连续信号") + "    ·    显式排斥编码    ·    纵向辅助", 17, Aqua);
            void Channels(float y, string name, int[]? counts)
            {
                Text(46, y, name, 17, Dim);
                if (counts == null) return;
                for (int i = 0; i < counts.Length; i++)
                {
                    bool diff = decision?.Brain != null && decision.Brain.Counts[i] != decision.Pulses[i];
                    Text(180 + i * 28, y, counts[i].ToString(), 19, diff ? Amber : White, true, true);
                }
            }
            Channels(h - 191, "输入脉冲", input?.Pulses);
            Channels(h - 151, !Neural ? "无需读出" : input != null && decision == null ? "等待读出" : "读出计数",
                decision?.Brain?.Counts);
            Text(mid, h - 227, "四轴操纵", 18, Aqua);
            string[] labels = ["滚转", "偏航", "俯仰", "油门"];
            for (int i = 0; i < 4; i++) Text(mid + 182 + i * 126, h - 227, labels[i], 17, Dim);
            void Axes(float y, string name, Controls? axes)
            {
                Text(mid, y, name, 17, Dim);
                float?[] values = [axes?.Roll, axes?.Yaw, axes?.Pitch, axes?.Thrust];
                for (int i = 0; i < 4; i++)
                    Text(mid + 151 + i * 126, y, values[i]?.ToString("+0.0000;-0.0000; 0.0000") ?? "—", 19, White, true);
            }
            Axes(h - 191, "本步已用", Tick == 0 ? null : frame.Aircraft.Applied);
            Axes(h - 151, input == null ? "本窗指令" : $"从 {input.Request.Tick + 1} 步起", decision?.Applied);
        }

        float bottom = show ? h - 276 : h - 125;
        Box(mid - 377, bottom - 38, 754, 38, Card);
        Text(mid, bottom - 12, $"仿真  {Tick / 120.0:F3} s     ·     累计墙钟  {wall.Elapsed.TotalSeconds:F2} s     ·     拖动进度条回看  /  ← → 逐步",
            17, White, center: true);
        Box(0, h - 108, w, 108, Dark);
        Text(26, h - 76, $"窗号  {(Window < 0 ? "—" : Window)}", 17, Dim);
        float track = w - 338;
        panel.Timeline = new Rect2(148, h - 107, track, 40);
        Box(148, h - 86, track, 5, new("355469"));
        Box(148, h - 86, track * flight.Tick / AvoidLayout.Steps, 5, new("7995ad"));
        Box(148, h - 86, track * Tick / AvoidLayout.Steps, 5, Aqua);
        if (flight.Nearest is int nearest) Box(147 + track * nearest / AvoidLayout.Steps, h - 94, 3, 21, Amber);
        panel.DrawCircle(new(148 + track * Tick / AvoidLayout.Steps, h - 84), 6, White);
        Text(w - 165, h - 76, "C   最近交会", 17, Amber);
        string action = error != "" ? "请按 R 重置" : !flight.Ready ? "加载中" : review >= 0 ? "返回现场" : flight.End != null ? "重置试飞" :
            !flight.Paused ? "暂停" : Tick == 0 ? "开始试飞" : "继续";
        var keys = new[] { Key.Space, Key.V, Key.T, Key.L, Key.M, Key.I, Key.B, Key.R, Key.Escape };
        string[] captions = [$"空格   {action}", show ? "V   隐藏双眼" : "V   显示双眼", $"T   {1.0 / period:0.##}×",
            "L   换场重置", "M   镜像重置", "I   换输入重置", "B   换编码重置", "R   重置", "Esc   退出"];
        float span = (w - 40) / keys.Length;
        for (int i = 0; i < keys.Length; i++)
            panel.Button(25 + span * i, h - 59, span - 10, keys[i], captions[i], i == 0);
        if (error != "")
        {
            Box(mid - 540, h / 2 - 26, 1080, 52, Dark);
            Text(mid, h / 2 + 6, error[..Math.Min(error.Length, 76)], 18, Amber, center: true);
        }
    }
}
