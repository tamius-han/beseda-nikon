using Godot;
using System;

// What a focus pull is doing right now: the stage, its time, and where in the sequence it is
public partial class PlayOverlay : Control
{
    public string Letters = ""; // the positions in playing order
    public int TextSize = 26;
    public float Bottom = 24;   // space left under the panel
    PlayStage stage;

    public PlayOverlay()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        Hide();
    }

    public void Update(PlayStage now)
    {
        stage = now;
        Visible = now != null && now.Index < Letters.Length;
        if (Visible) QueueRedraw();
    }

    public string Title => stage == null ? ""
        : !stage.Moving ? $"Holding at {Letters[stage.Index]}"
        : stage.Index == 0 ? $"Going to start: {Letters[0]}"
        : $"Moving {Letters[stage.Index - 1]} → {Letters[stage.Index]}";

    public override void _Draw()
    {
        if (stage == null) return;
        var font = ThemeDB.FallbackFont;
        int size = TextSize;
        float pad = size * 0.5f, width = Math.Min(size * 22, Size.X - 24), height = size * 4.6f;
        var box = new Rect2((Size.X - width) / 2, Size.Y - Bottom - height, width, height);
        DrawRect(box, new Color(0.08f, 0.08f, 0.08f, 0.9f));
        float left = box.Position.X + pad, inner = width - 2 * pad, y = box.Position.Y + pad + size;

        double passed = (System.Environment.TickCount64 - stage.Start) / 1000.0;
        DrawString(font, new Vector2(left, y), Title, fontSize: size);
        // the way to the first position has no set time
        if (stage.Ms > 0)
            DrawString(font, new Vector2(left, y), $"{passed:0.0} / {stage.Ms / 1000.0:0.0} s",
                HorizontalAlignment.Right, inner, size);

        y += size * 0.5f;
        var accent = new Color(0.2f, 0.4f, 0.8f);
        DrawRect(new Rect2(left, y, inner, size * 0.35f), new Color(1, 1, 1, 0.2f));
        if (stage.Ms > 0)
            DrawRect(new Rect2(left, y, inner * (float)Math.Min(1, passed * 1000 / stage.Ms), size * 0.35f),
                stage.Moving ? new Color(1, 0.8f, 0) : accent);

        // the whole sequence; on the way the position ahead is outlined, on arrival filled
        y += size * 0.8f;
        float cell = Math.Min(size * 1.8f, inner / Letters.Length);
        int letter = Math.Min(size, (int)(cell * 0.8f));
        for (int i = 0; i < Letters.Length; i++)
        {
            var at = new Rect2(left + i * cell + 2, y, cell - 4, size * 1.4f);
            if (i == stage.Index && !stage.Moving) DrawRect(at, accent);
            else if (i == stage.Index) DrawRect(at, new Color(1, 0.8f, 0), false, 3);
            DrawString(font, new Vector2(at.Position.X, y + size * 0.7f + letter * 0.36f), $"{Letters[i]}",
                HorizontalAlignment.Center, at.Size.X, letter, i < stage.Index ? Colors.Gray : Colors.White);
        }
        DrawString(font, new Vector2(left, y + size), "B stops", HorizontalAlignment.Right, inner, (int)(size * 0.7f),
            Letters.Length * cell < inner - size * 4 ? Colors.Gray : Colors.Transparent);
    }
}
