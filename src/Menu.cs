using Godot;
using System;

public partial class Menu : PanelContainer
{
    static readonly (string name, ushort code)[] Rows =
        { ("ISO", 0x500F), ("Aperture", 0x5007), ("Shutter", 0xD100), ("Exposure comp.", 0x5010), ("White balance", 0x5005), ("AF mode", 0xD061) };
    Camera cam;
    public Camera Cam { set => cam = value; }
    [Export] public StyleBox Normal, Selected; // row backgrounds
    readonly PanelContainer[] lines = new PanelContainer[7];
    readonly Label[] values = new Label[6];
    Label modeTitle;
    CheckButton reset;
    readonly ConfigFile config = new();
    int row;
    Vector2 held;
    double wait;

    public bool ResetAfterShot => reset.ButtonPressed;

    public override void _Ready()
    {
        string[] ids = { "Iso", "Aperture", "Shutter", "Ev", "WhiteBalance", "AfMode" };
        for (int i = 0; i < ids.Length; i++)
        {
            lines[i] = GetNode<PanelContainer>($"%{ids[i]}Row");
            values[i] = GetNode<Label>($"%{ids[i]}Value");
        }
        lines[6] = GetNode<PanelContainer>("%ResetRow");
        modeTitle = GetNode<Label>("%ModeTitle");
        reset = GetNode<CheckButton>("%Reset");
        config.Load("user://settings.cfg");
        reset.ButtonPressed = config.GetValue("ui", "reset_zoom", true).AsBool();
        reset.Toggled += on =>
        {
            config.SetValue("ui", "reset_zoom", on);
            config.Save("user://settings.cfg");
        };
        Hide(); // left visible in the scene so it can be edited
    }

    public void Toggle() => cam.MenuOpen = Visible = !Visible;

    uint Value(ushort code) => cam.Props.TryGetValue(code, out var p) ? p.Current : 0;

    public void Step(double delta)
    {
        var v = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down", 0.3f);
        var dir = v == Vector2.Zero ? v : Math.Abs(v.X) > Math.Abs(v.Y)
            ? new Vector2(Math.Sign(v.X), 0) : new Vector2(0, Math.Sign(v.Y));
        wait -= delta;
        if (dir != Vector2.Zero && (dir != held || wait <= 0))
        {
            // the further the stick is pushed, the shorter the repeat interval
            wait = dir != held ? 0.35 : Mathf.Lerp(0.4f, 0.06f, Math.Min(v.Length(), 1f));
            row = Mathf.PosMod(row + (int)dir.Y, lines.Length);
            if (dir.X != 0) Change((int)dir.X);
        }
        held = dir;
        for (int i = 0; i < lines.Length; i++)
            lines[i].AddThemeStyleboxOverride("panel", i == row ? Selected : Normal);
        for (int i = 0; i < Rows.Length; i++) values[i].Text = $"<  {Show(Code(i))}  >";
        modeTitle.Text = $"Mode {InfoOverlay.ModeName(Value(0x500E))}";
        for (int i = 0; i < Rows.Length; i++)
            values[i].Modulate = cam.Editable(Code(i)) ? Colors.White : new Color(0.45f, 0.45f, 0.45f);
    }

    // some bodies report AF mode under 0xD161 rather than 0xD061
    ushort Code(int i) => Rows[i].code == 0xD061 && !cam.Props.ContainsKey(0xD061) ? (ushort)0xD161 : Rows[i].code;

    void Change(int by)
    {
        if (row == Rows.Length) { reset.ButtonPressed = by > 0; return; }
        var code = Code(row);
        if (!cam.Editable(code)) return;
        if (!cam.Props.TryGetValue(code, out var p) || p.Values.Length == 0) return;
        if (code == 0x500F && Value(0xD054) == 1) cam.Set(0xD054, 0);
        int i = Array.IndexOf(p.Values, p.Current);
        cam.Set(code, p.Values[Math.Clamp(i + by, 0, p.Values.Length - 1)]);
    }

    // Aperture and shutter have no auto value of their own: it comes from the
    // exposure mode (1 M, 2 P, 3 A, 4 S), which the mode dial may lock.
    public void Auto()
    {
        if (row == Rows.Length) return;
        var code = Rows[row].code;
        uint mode = Value(0x500E);
        if (code == 0x500F) cam.Set(0xD054, 1);
        else if (code == 0x5005) cam.Set(0x5005, 2);
        else if (code == 0x5010) cam.Set(0x5010, 0);
        else if (code == 0x5007 && mode is 1 or 3) cam.Set(0x500E, mode == 1 ? 4u : 2u);
        else if (code == 0xD100 && mode is 1 or 4) cam.Set(0x500E, mode == 1 ? 3u : 2u);
    }

    string Show(ushort code)
    {
        if (!cam.Props.TryGetValue(code, out var p)) return "...";
        uint v = p.Current, mode = Value(0x500E);
        return code switch
        {
            0xD061 or 0xD161 => v switch { 0 => "AF-S", 1 => "AF-C", 2 => code == 0xD061 ? "AF-F" : "AF-A", 3 or 4 => "MF", _ => $"{v}" },
            0x500F => Value(0xD054) == 1 ? $"Auto ({Value(0xD0B5)})" : $"{v}",
            0x5007 => $"f/{v / 100.0}" + (mode is 2 or 4 ? " (auto)" : ""),
            0x5010 => $"{(short)v / 1000.0:+0.0;-0.0;0} EV",
            0xD100 => Shutter(v) + (mode is 2 or 3 ? " (auto)" : ""),
            _ => v switch
            {
                2 => "Auto", 4 => "Sunny", 5 => "Fluorescent", 6 => "Incandescent", 7 => "Flash",
                0x8010 => "Cloudy", 0x8011 => "Shade", 0x8012 => "Kelvin", 0x8013 => "Preset",
                0x8016 => "Natural auto", _ => $"0x{v:X4}"
            }
        };
    }

    public static string Shutter(uint v)
    {
        uint num = v >> 16, den = v & 0xFFFF;
        if (v == 0xFFFFFFFF) return "Bulb";
        if (den == 0 || v >= 0xFFFFFFFD) return "Special";
        if (den == 1) return $"{num}s";
        return num == 1 ? $"1/{den}" : $"{(double)num / den:0.##}s";
    }
}
