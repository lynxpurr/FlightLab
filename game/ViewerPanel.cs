using Godot;

namespace FlightLab;

internal partial class ViewerPanel : Control
{
    readonly Font chinese = new SystemFont { FontNames = ["Microsoft YaHei UI", "Microsoft YaHei", "SimHei"] };
    readonly Font mono = new SystemFont { FontNames = ["Consolas", "Segoe UI"], FontWeight = 700 };
    readonly List<(Rect2 Box, Key Key)> buttons = new();
    public Action? DrawPanel;
    public Action<Key>? Pressed;
    public Action<float>? Seek;
    public Rect2 Timeline;
    bool dragging;

    public override void _Draw()
    {
        buttons.Clear();
        DrawPanel?.Invoke();
    }

    public override void _Input(InputEvent e)
    {
        void SeekTo(float x) => Seek?.Invoke(Math.Clamp((x - Timeline.Position.X) / Timeline.Size.X, 0, 1));
        if (dragging && e is InputEventMouseMotion motion && motion.ButtonMask.HasFlag(MouseButtonMask.Left))
            SeekTo(motion.Position.X);
        if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left } click) return;
        dragging = click.Pressed && Seek != null && Timeline.HasPoint(click.Position);
        if (!click.Pressed) return;
        if (dragging) { SeekTo(click.Position.X); return; }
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
