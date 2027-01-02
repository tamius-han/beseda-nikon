using Godot;
using System;

// top right while recording: the red circle, time recorded and time left
public partial class RecordOverlay : Control
{
    public int TextSize = 26;
    public float Top = 12;
    RecordState state;

    public RecordOverlay()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        Hide();
    }

    public void Update(RecordState now)
    {
        state = now;
        Visible = now != null;
        if (Visible) QueueRedraw();
    }

    static string Clock(long ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms)) is var t && t.TotalHours >= 1
        ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");

    public override void _Draw()
    {
        if (state == null) return;
        var font = GetThemeDefaultFont();
        int size = TextSize;
        float pad = size * 0.5f, width = size * 8.5f, line = size * 1.35f;
        var box = new Rect2(Size.X - width - 12, Top, width, 3 * line + 2 * pad);
        DrawRect(box, new Color(0.08f, 0.08f, 0.08f, 0.85f));
        float left = box.Position.X + pad, inner = width - 2 * pad, y = box.Position.Y + pad + size;

        DrawCircle(new Vector2(left + size * 0.4f, y - size * 0.35f), size * 0.4f, new Color(1, 0.1f, 0.1f));
        DrawString(font, new Vector2(left + size * 1.2f, y), "Recording", fontSize: size);

        long now = System.Environment.TickCount64;
        void Row(string name, string value)
        {
            y += line;
            DrawString(font, new Vector2(left, y), name, fontSize: size, modulate: Colors.LightGray);
            DrawString(font, new Vector2(left, y), value, HorizontalAlignment.Right, inner, size);
        }
        Row("Time", state.Start < 0 ? "--:--" : Clock(now - state.Start));
        Row("Left", state.LeftMs < 0 ? "--:--" : Clock(state.LeftMs - (now - state.LeftAt)));
    }
}
