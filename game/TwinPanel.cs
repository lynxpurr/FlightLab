using Godot;
using P = Godot.Vector2;

namespace FlightLab;

internal partial class TwinPanel : Control
{
    readonly Font chinese = new SystemFont { FontNames = ["Microsoft YaHei UI", "Microsoft YaHei", "SimHei"] };
    readonly Font mono = new SystemFont { FontNames = ["Consolas", "Segoe UI"], FontWeight = 700 };
    readonly List<(Rect2 Box, Key Key)> buttons = new();
    public Action? DrawPanel;
    public Action<Key>? Pressed;

    public override void _Draw()
    {
        buttons.Clear();
        DrawPanel?.Invoke();
    }

    public override void _Input(InputEvent e)
    {
        if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        foreach (var button in buttons)
            if (button.Box.HasPoint(click.Position)) { Pressed?.Invoke(button.Key); return; }
    }

    public void Text(float x, float y, string text, int size, Color color, bool digits = false, bool center = false)
    {
        var font = digits ? mono : chinese;
        if (center) x -= font.GetStringSize(text, fontSize: size).X / 2;
        DrawString(font, new(x, y), text, fontSize: size, modulate: color);
    }

    public void Button(float x, float y, float width, Key key, string label, bool active = false)
    {
        var box = new Rect2(x, y, width, 44);
        buttons.Add((box, key));
        DrawRect(box, active ? new("68efde") : box.HasPoint(GetLocalMousePosition()) ? new("31536a") : new("1b3548"));
        Text(x + width / 2, y + 29, label, 17, active ? new("082030") : new("ebf6ff"), center: true);
    }
}

public partial class TwinViewer
{
    static readonly Color Aqua = new("63f5e6"), Amber = new("ffbd6b"), White = new("f3faff"),
        Dim = new("b4cddd"), Dark = new("091e30f5"), Card = new("0c2438e8");

    void DrawPanel()
    {
        var size = GetViewport().GetVisibleRect().Size;
        float w = size.X, h = size.Y, mid = w / 2;
        var f = flight.Frame;
        bool ready = flight.Ready, done = f.End != null, paused = flight.Paused;
        string status = error != "" ? "启动或运行失败" : !ready ? "正在加载" : done ? "试飞结束" :
            paused ? f.Tick == 0 ? "等待开始" : "已暂停" : "共飞中";
        void Box(float x, float y, float width, float height, Color color) =>
            panel.DrawRect(new Rect2(x, y, width, height), color);
        void Label(float x, float y, string text, int font, Color color, bool number = false, bool center = false) =>
            panel.Text(x, y, text, font, color, number, center);

        void Marker(Seat seat, Color color)
        {
            if (view == (int)seat + 1) return;
            P? last = null;
            for (int i = 0; i < frames.Count; i += 3)
            {
                var point = Vec(frames[i].At(seat).Position);
                if (camera.IsPositionBehind(point)) { last = null; continue; }
                var here = camera.UnprojectPosition(point);
                if (last is P start && i < f.Tick - 8 * magnification)
                {
                    panel.DrawLine(start, here, new Color("122e4799"), 5, true);
                    panel.DrawLine(start, here, color, 2.5f, true);
                }
                last = here;
            }
            var pos = Vec(f.At(seat).Position);
            if (camera.IsPositionBehind(pos)) return;
            P p = camera.UnprojectPosition(pos);
            if (p.X < 28 || p.X > w - 28 || p.Y < 136 || p.Y > h - 100) return;
            float offset = view == 0 ? 68 : 39;
            panel.DrawLine(p + new P(0, -offset), p + new P(0, -offset + 21), Dark, 2);
            Box(p.X - 18, p.Y - offset - 29, 36, 29, Dark);
            Label(p.X, p.Y - offset - 7, seat.ToString(), 23, color, true, true);
        }

        void Pilot(Seat seat, float x, Color accent)
        {
            var local = f.At(seat).Local;
            var d = flight.Latest?[(int)seat];
            Box(x, 98, 310, 149, Card);
            Box(x, 98, 4, 149, accent);
            Label(x + 19, 131, seat.ToString(), 27, accent, true);
            Label(x + 49, 130, flight.Neural ? "神经驾驶" : "规则教师", 18, White);
            Label(x + 204, 130, d == null ? "等待首窗" : d.Request.Sense.Other.Visible ? "可见同伴" : "视野外", 16, Dim);
            Label(x + 19, 166, $"{local.Airspeed,5:F1} m/s", 19, White, true);
            Label(x + 143, 166, $"{local.Height:F1} m", 19, White, true);
            Label(x + 19, 198, "坡度", 16, Dim);
            Label(x + 66, 198, $"{local.Bank / Flight.Rad:+0.0;-0.0;0.0}°", 19, White, true);
            Label(x + 143, 198, "滚转", 16, Dim);
            Label(x + 190, 198, $"{f.At(seat).Applied.Roll:+0.000;-0.000;0.000}", 19, White, true);
            Label(x + 19, 230, flight.Neural ? "总放电" : "总脉冲", 16, Dim);
            Label(x + 83, 230, d == null ? "—" : $"{d.Brain?.Spikes ?? d.Pulses.Sum()}", 19, accent, true);
            Label(x + 143, 230, flight.Neural ? "读出" : "输入", 16, Dim);
            var channels = d?.Brain?.Counts ?? d?.Pulses;
            for (int i = 0; i < 18; i++)
            {
                float bar = Math.Clamp((channels?[i] ?? 0) * 2.4f, 0, 21);
                Box(x + 190 + i * 5.8f, 228 - bar, 4, 2 + bar, bar > 0 ? accent : Dim);
            }
        }

        Marker(Seat.A, Aqua);
        Marker(Seat.B, Amber);
        Box(0, 0, w, 76, Dark);
        for (int i = 0; i < 3; i++)
            panel.DrawLine(new(30 + i * 11, 51), new(44 + i * 11, 24), i == 2 ? Amber : Aqua, 6, true);
        Label(84, 46, "FLYBRAIN", 28, White, true);
        Label(225, 45, "MA-03   /   双机共飞", 20, Dim);
        Label(mid, 46, (flight.Neural ? "双脑实时计算" : "规则教师演示") + "   ·   " + status,
            22, error != "" || !flight.Neural ? Amber : Aqua, center: true);
        Label(w - 296, 45, "双机净距", 18, Dim);
        Label(w - 194, 48, $"{f.Gap.Metres,7:F2} m", 29, White, true);
        Pilot(Seat.A, 28, Aqua);
        Pilot(Seat.B, w - 338, Amber);

        string hint = view == 3 ? "右键拖动转向    WASD 平移    Q / E 升降    Shift 加速" :
            view == 0 ? $"双机跟随    ·    机模 ×{magnification:0}    M 切换大小    ·    滚轮缩放" :
            $"跟随 {(view == 1 ? "A" : "B")}    ·    机模原尺寸    ·    滚轮缩放";
        Box(mid - 280, h - 160, 560, 36, Card);
        Label(mid, h - 136, hint, 16, White, center: true);
        Box(0, h - 110, w, 110, Dark);
        Label(30, h - 79, $"{f.Tick / 120.0:0.00} / {TwinScene.Steps / 120.0:0.00} s", 20, White, true);
        Label(w - 202, h - 79, $"控制窗   {decisions.Count:00} / {TwinScene.Steps / Exploration.WindowSteps}", 17, Dim);
        float track = w - 442, filled = track * f.Tick / TwinScene.Steps;
        Box(210, h - 89, track, 5, new("355469"));
        Box(210, h - 89, filled, 5, Aqua);
        panel.DrawCircle(new(210 + filled, h - 86), 6, White);
        float y = h - 60;
        panel.Button(28, y, 168, Key.Space, done ? "空格  再飞一次" : !paused ? "空格  暂停" : f.Tick == 0 ? "空格  开始共飞" : "空格  继续", true);
        panel.Button(207, y, 114, Key.T, $"T   {1.0 / period:0.##}×");
        string[] names = ["双机", "跟随 A", "跟随 B", "自由视角"];
        for (int i = 0; i < names.Length; i++)
            panel.Button(mid - 295 + 150 * i, y, 140, Key.Key1 + i, $"{i + 1}   {names[i]}", i == view);
        panel.Button(w - 292, y, 130, Key.R, "R   重飞");
        panel.Button(w - 151, y, 123, Key.Escape, "Esc   退出");

        if (error != "" || !ready || paused && f.Tick == 0)
        {
            string help = error != "" ? error[..Math.Min(error.Length, 72)] :
                !ready ? "正在准备两个驾驶实例…" : "按空格开始   ·   1–4 切换视角";
            float width = error == "" ? 400 : 1100;
            Box(mid - width / 2, h - 238, width, 52, Dark);
            Label(mid, h - 205, help, 20, error == "" ? White : Amber, center: true);
        }
    }
}
