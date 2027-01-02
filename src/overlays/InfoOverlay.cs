using Godot;
using System;

public partial class InfoOverlay : RichTextLabel
{
    readonly Control meter = new();
    Texture2D icon;
    double ev;
    int size = 32;

    public override void _Ready()
    {
        icon = GD.Load<Texture2D>("res://img/icons/exposure.svg");
        meter.MouseFilter = MouseFilterEnum.Ignore;
        meter.Draw += DrawMeter;
        AddChild(meter);
    }

    // Height of the text plus the meter, for keeping other things clear of it
    public float Block => Visible ? Size.Y + size * 1.4f : 0;

    public static string ModeName(uint mode) => mode switch { 1 => "M", 2 => "P", 3 => "A", 4 => "S", 0x8010 => "AUTO", _ => "?" };

    // red: can't be changed; otherwise blue when automatic, orange when manual
    static string Paint(string s, bool auto, bool editable = true) =>
        $"[color={(!editable ? "#f00" : auto ? "#aaf" : "#fa8")}]{s}[/color]";

    public void Update(Camera cam, int zoom, int rot, bool autoRot, int textSize, bool top, int pad, bool locked)
    {
        uint V(ushort c) => cam.Props.TryGetValue(c, out var p) ? p.Current : 0;
        uint mode = V(0x500E);
        bool autoIso = V(0xD054) == 1;
        var time = Menu.Shutter(V(0xD100));
        if (char.IsDigit(time[^1])) time += "s";
        size = textSize;
        AddThemeFontSizeOverride("normal_font_size", size);
        Text = $"[center]{Paint(ModeName(mode), false, false)}   "
            + $"ISO {Paint($"{V(autoIso ? (ushort)0xD0B5 : (ushort)0x500F)}", autoIso, cam.Editable(0x500F))}   "
            + $"f/{Paint($"{V(0x5007) / 100.0}", mode is 2 or 4, cam.Editable(0x5007))}   "
            + $"{Paint(time, mode is 2 or 3, cam.Editable(0xD100))}   "
            + $"EV {Paint($"{(short)V(0x5010) / 1000.0:+0.0;-0.0;0}", false, cam.Editable(0x5010))}   "
            + (locked ? "[color=#fd4]AE-L[/color]   " : "")
            + $"[img=0x{size}]res://img/icons/zoom.svg[/img] {Paint($"{zoom}", false)}   "
            + $"[img=0x{size}]res://img/icons/rotate.svg[/img] {Paint($"{(rot == 180 ? 180 : -rot)}", autoRot)}[/center]";

        ev = (sbyte)V(0xD1B1) / 6.0; // light meter; assumed: positive = over, 1/6 stops
        var screen = GetViewportRect().Size;
        Size = new Vector2(screen.X, GetContentHeight());
        // the meter sits on the inner side of the text
        Position = new Vector2(0, top ? pad : screen.Y - pad - Size.Y);
        meter.Position = new Vector2(screen.X / 2, top ? Size.Y : -size * 1.4f);
        meter.QueueRedraw();
    }

    void Stroke(Vector2 a, Vector2 b, float width = 2)
    {
        meter.DrawLine(a, b, Colors.Black, width + 4);
        meter.DrawLine(a, b, Colors.White, width);
    }

    // the usual camera scale: -3 .. +3 stops in thirds, centred on x = 0
    void DrawMeter()
    {
        float stop = size * 1.8f, y = size * 0.9f, half = stop * 3;
        for (int i = -9; i <= 9; i++)
        {
            float x = i * stop / 3;
            Stroke(new Vector2(x, y), new Vector2(x, y - size * (i == 0 ? 0.6f : i % 3 == 0 ? 0.4f : 0.2f)));
        }
        float at = (float)Math.Clamp(ev, -3, 3) * stop;
        if (ev != 0) Stroke(new Vector2(0, y + 6), new Vector2(at, y + 6), 4);
        Stroke(new Vector2(at, y + 3), new Vector2(at, y + size * 0.4f), 5);
        meter.DrawTextureRect(icon, new Rect2(-half - size * 1.6f, y - size * 0.8f, size, size), false);
        var label = new Vector2(half + size * 0.6f, y);
        var text = $"{ev:+0.0;-0.0;0.0}";
        meter.DrawStringOutline(GetThemeDefaultFont(), label, text, fontSize: size, size: 8, modulate: Colors.Black);
        meter.DrawString(GetThemeDefaultFont(), label, text, fontSize: size);
    }
}
