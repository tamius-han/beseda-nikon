using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Full screen camera settings, tabs on the left. Every list holds what the camera offers.
public partial class SettingsMenu : Control
{
    record Row(string Name, ushort Code, string Labels = "");

    static readonly (string Tab, Row[] Rows)[] Tabs =
    [
        ("Image", [
            new("Recording destination", 1), new("Save images to", 2),
            new("Quality", 0x5004, "0=JPEG basic,1=JPEG normal,2=JPEG fine,3=TIFF,4=RAW,5=RAW + basic,6=RAW + normal,7=RAW + fine"),
            new("Size", 0x5003),
            new("Raw compression", 0xD016), new("Raw bit depth", 0xD149, "0=12-bit,1=14-bit"),
            new("Color space", 0xD032, "0=sRGB,1=Adobe RGB"), new("Capture area", 0xD030),
            new("White balance", 0x5005, "2=Auto,4=Sunny,5=Fluorescent,6=Incandescent,7=Flash,32784=Cloudy,32785=Shade,32786=Kelvin,32787=Preset,32790=Natural auto"),
            new("Auto WB options", 0), new("WB preset", 0xD01F), new("WB color temperature", 0xD01E),
            new("WB tuning", 3),
            new("Active D-Lighting", 0xD14E, "0=Extra high,1=High,2=Normal,3=Low,4=Off,5=Auto"),
            new("Picture Control", 0xD200, "1=Standard,2=Neutral,3=Vivid,4=Monochrome,5=Portrait,6=Landscape,7=Flat,8=Auto"),
            new("Long exposure NR", 0xD06B, "0=Off,1=On"), new("High ISO NR", 0xD070, "0=Off,1=Low,2=Normal,3=High"),
            new("Auto distortion correction", 0xD0F8, "0=Off,1=On") ]),
        ("Movie", [
            new("Quality", 0xD0A7), new("File type", 0xD0AF), new("Recording size", 0xD0A0),
            new("Electronic VR", 0xD314, "0=Off,1=On"), new("Microphone sensitivity", 0xD0A2),
            new("Microphone level", 0xD0A8), new("Flicker reduction", 0xD034), new("Attenuator", 0xD23D, "0=Off,1=On"),
            new("White balance", 0xD23A), new("Picture Control", 0xD237) ]),
        ("Flash", [
            new("Flash mode", 0x500C), new("Flash compensation", 0xD126), new("External flash compensation", 0xD124),
            new("Flash sync speed", 0xD074), new("Flash shutter speed", 0xD075), new("Auto ISO flash limit", 0xD199) ])
    ];

    Camera cam;
    VBoxContainer rows;
    Label title;
    FileDialog picker;
    ValuePicker list; // the options of the chosen setting
    readonly List<(Row row, Button button)> shown = new();
    int tab, at;                 // open tab and chosen row
    double wait, repeat;
    Vector2I held;               // direction being held
    bool fresh = true;           // whatever is held now opened the menu
    Bindings binds;
    readonly Dictionary<string, ulong> last = new(); // when each command last came
    readonly List<(TextureRect icon, Label label, int pad, string key)> hints = new();

    public static SettingsMenu Create(Camera cam, Bindings binds)
    {
        var m = new SettingsMenu { cam = cam, binds = binds, Visible = false };
        m.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var back = new ColorRect { Color = new Color(0.08f, 0.08f, 0.08f) };
        back.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        m.AddChild(back);
        var split = new HBoxContainer();
        split.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 16);
        m.AddChild(split);
        var side = new VBoxContainer { CustomMinimumSize = new Vector2(200, 0) };
        split.AddChild(side);
        for (int i = 0; i < Tabs.Length; i++)
        {
            int index = i;
            var b = new Button { Text = Tabs[i].Tab, FocusMode = FocusModeEnum.None };
            b.Pressed += () => m.ShowTab(index);
            side.AddChild(b);
        }
        foreach (var (pad, key, what) in new[] { (9, "PgUp", "previous tab"), (10, "PgDn", "next tab"), (0, "Enter", "options"), (1, "Esc", "back") })
        {
            var line = new HBoxContainer();
            var icon = new TextureRect { CustomMinimumSize = new Vector2(36, 36), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
            var label = new Label { Text = what };
            line.AddChild(icon);
            line.AddChild(label);
            side.AddChild(line);
            m.hints.Add((icon, label, pad, $"{key}: {what}"));
        }
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        split.AddChild(right);
        right.AddChild(m.title = new Label());
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = true };
        right.AddChild(scroll);
        scroll.AddChild(m.rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        m.picker = new FileDialog { FileMode = FileDialog.FileModeEnum.OpenDir, Access = FileDialog.AccessEnum.Filesystem, Size = new Vector2I(900, 600) };
        m.picker.DirSelected += dir => m.Store("saveTo", dir);
        m.AddChild(m.picker);
        StyleBoxFlat Box(Color colour, int margin)
        {
            var box = new StyleBoxFlat { BgColor = colour };
            box.SetCornerRadiusAll(6);
            box.SetContentMarginAll(margin);
            return box;
        }
        m.list = ValuePicker.Create(m, Box(new Color(0.18f, 0.18f, 0.18f), 10), Box(Colors.Transparent, 6), Box(new Color(0.2f, 0.4f, 0.8f), 6));
        return m;
    }

    // the choices made here that live on the computer
    static string Load(string key, string fallback)
    {
        var c = new ConfigFile();
        c.Load("user://ui.cfg");
        return c.GetValue("capture", key, fallback).AsString();
    }

    void Store(string key, string value)
    {
        var c = new ConfigFile();
        c.Load("user://ui.cfg");
        c.SetValue("capture", key, value);
        c.Save("user://ui.cfg");
        Apply();
    }

    public void Apply()
    {
        cam.RecordTo = Load("recordTo", "0").ToInt();
        cam.SaveTo = Load("saveTo", OS.GetSystemDir(OS.SystemDir.Pictures));
        if (cam.SaveTo == "") cam.SaveTo = ProjectSettings.GlobalizePath("user://photos"); // no Pictures folder
    }

    public void Open()
    {
        var codes = Tabs.SelectMany(t => t.Rows).Select(r => (uint)r.Code).Where(c => c >= 0x5004).Concat(new uint[] { 0xD017, 0xD018, 0xD019, 0xD01A, 0xD01B, 0xD01C, 0xD01D, 0xD15E });
        cam.Commands.Enqueue(("settings_read", codes.ToArray()));
        Show();
        fresh = true;
        // further copies of the press that opened the menu are not a new one
        last["accept"] = Time.GetTicksMsec();
        ShowHints();
        ShowTab(tab);
    }

    void ShowTab(int index)
    {
        list.Close();
        tab = Mathf.PosMod(index, Tabs.Length);
        title.Text = Tabs[tab].Tab + " settings";
        foreach (var child in rows.GetChildren()) { rows.RemoveChild(child); child.QueueFree(); }
        shown.Clear();
        foreach (var row in Tabs[tab].Rows)
        {
            var button = new Button { Alignment = HorizontalAlignment.Left };
            int n = shown.Count;
            button.FocusEntered += () => at = n;
            button.Pressed += () => { at = n; Activate(row); };
            rows.AddChild(button);
            shown.Add((row, button));
        }
        at = 0;
        Refresh();
        shown[0].button.GrabFocus();
    }

    // tuning belongs to the white balance in use
    ushort CodeOf(Row row) => row.Code != 3 ? row.Code
        : !cam.Props.TryGetValue(0x5005, out var wb) ? (ushort)0 : (ushort)(wb.Current switch
        {
            2 => (ushort)0xD017, 6 => 0xD018, 5 => 0xD019, 4 => 0xD01A, 7 => 0xD01B, 32784 => 0xD01C, 32785 => 0xD01D, 32790 => 0xD15E, _ => (ushort)0
        });

    static string Label(Row row, uint value) =>
        row.Labels.Split(',').Select(p => p.Split('=')).FirstOrDefault(p => p.Length == 2 && p[0] == $"{value}")?[1] ?? $"{value}";

    // null = cannot be chosen now
    string Value(Row row)
    {
        if (row.Code == 1) return new[] { "Camera", "PC", "Camera + PC" }[cam.RecordTo];
        if (row.Code == 2) return cam.RecordTo == 0 ? null : cam.SaveTo;
        if (row.Code == 0x5003) return cam.ImageSizes.Length == 0 ? null : cam.ImageSize;
        return cam.Props.TryGetValue(CodeOf(row), out var p) && cam.Editable(CodeOf(row)) ? Label(row, p.Current) : null;
    }

    void Change(Row row, int by)
    {
        if (Value(row) == null) return;
        if (row.Code == 1) Store("recordTo", $"{Mathf.PosMod(cam.RecordTo + by, 3)}");
        else if (row.Code == 2) Browse();
        else if (row.Code == 0x5003)
            cam.Commands.Enqueue(("image_size", [(uint)Mathf.PosMod(Array.IndexOf(cam.ImageSizes, cam.ImageSize) + by, cam.ImageSizes.Length)]));
        else if (cam.Props.TryGetValue(CodeOf(row), out var p) && p.Values.Length > 0)
            cam.Set(CodeOf(row), p.Values[Mathf.PosMod(Array.IndexOf(p.Values, p.Current) + by, p.Values.Length)]);
    }

    // everything the setting can be set to, null if there is no list
    Choices Options(Row row)
    {
        if (Value(row) == null) return null;
        if (row.Code == 1)
            return new(["Camera", "PC", "Camera + PC"], cam.RecordTo, i => Store("recordTo", $"{i}"));
        if (row.Code == 0x5003)
            return new(cam.ImageSizes, Array.IndexOf(cam.ImageSizes, cam.ImageSize), i => cam.Commands.Enqueue(("image_size", [(uint)i])));
        var code = CodeOf(row);
        if (!cam.Props.TryGetValue(code, out var p) || p.Values.Length == 0) return null;
        return new(Array.ConvertAll(p.Values, v => Label(row, v)), Array.IndexOf(p.Values, p.Current), i => cam.Set(code, p.Values[i]));
    }

    // A or a click
    void Activate(Row row)
    {
        if (row.Code == 2) { if (Value(row) != null) Browse(); }
        else if (Options(row) is { } options) list.Open(row.Name, options);
    }

    // the folder picker starts where photos go now, or as near to it as exists
    void Browse()
    {
        var dir = cam.SaveTo;
        while (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir)) dir = System.IO.Path.GetDirectoryName(dir);
        if (!string.IsNullOrEmpty(dir)) picker.CurrentDir = dir;
        picker.PopupCentered();
    }

    void Refresh()
    {
        foreach (var (row, button) in shown)
        {
            var value = Value(row);
            button.Text = $"{row.Name}:   {value ?? (row.Code == 2 ? "-" : "not available")}";
            button.Modulate = new Color(1, 1, 1, value == null ? 0.4f : 1);
        }
    }

    // pictures of the buttons for pad users, key names otherwise
    void ShowHints()
    {
        foreach (var (icon, label, pad, key) in hints)
        {
            icon.Texture = DialogButtons.UsingPad ? DialogButtons.Picture(this, pad) : null;
            icon.Visible = icon.Texture != null;
            label.Text = icon.Visible ? key[(key.IndexOf(' ') + 1)..] : DialogButtons.UsingPad ? $"{Bindings.PadName(pad)}: {key[(key.IndexOf(' ') + 1)..]}" : key;
        }
    }

    // The stick, the d-pad and the arrow keys are read as one direction, so that a controller
    // that reports a press twice still moves one step
    Vector2I Direction()
    {
        var pads = Input.GetConnectedJoypads();
        bool Down(Key key, JoyButton b) => Input.IsKeyPressed(key) || pads.Any(d => Input.IsJoyButtonPressed(d, b));
        var d = new Vector2I((Down(Key.Right, JoyButton.DpadRight) ? 1 : 0) - (Down(Key.Left, JoyButton.DpadLeft) ? 1 : 0),
            (Down(Key.Down, JoyButton.DpadDown) ? 1 : 0) - (Down(Key.Up, JoyButton.DpadUp) ? 1 : 0));
        if (d != Vector2I.Zero) return d.Y != 0 ? new(0, d.Y) : d;
        foreach (int pad in pads)
        {
            var v = new Vector2(Input.GetJoyAxis(pad, JoyAxis.LeftX), Input.GetJoyAxis(pad, JoyAxis.LeftY));
            // past halfway to start; a little slack before it counts as let go
            float need = held != Vector2I.Zero ? 0.4f : 0.5f;
            if (Math.Max(Math.Abs(v.X), Math.Abs(v.Y)) > need)
                return Math.Abs(v.X) > Math.Abs(v.Y) ? new(Math.Sign(v.X), 0) : new(0, Math.Sign(v.Y));
        }
        return Vector2I.Zero;
    }

    public override void _Process(double delta)
    {
        if (!Visible) return;
        if (picker.Visible) { fresh = true; return; }
        if ((wait -= delta) <= 0)
        {
            wait = 0.2;
            Refresh();
        }
        var dir = Direction();
        if (fresh) { (fresh, held, repeat) = (false, dir, double.MaxValue); return; }
        if (list.IsOpen)
        {
            // follow the camera, and sit beside the middle of the screen, level with the row
            if (Options(shown[at].row) is { } options) list.Sync(options);
            else list.Close();
            list.Beside(new Rect2(0, 0, Size.X * 0.55f, Size.Y), shown[at].button.GlobalPosition.Y);
        }

        // one step per push; repeats only once held for half a second
        if (dir != held) (held, repeat) = (dir, 0.5);
        else if (dir == Vector2I.Zero || (repeat -= delta) > 0) return;
        else repeat = 0.15;
        if (dir.Y != 0 && list.IsOpen) list.Move(dir.Y);
        else if (dir.Y != 0)
        {
            at = Mathf.PosMod(at + dir.Y, shown.Count);
            shown[at].button.GrabFocus();
        }
        else if (dir.X != 0) Step(shown[at].row, dir.X);
    }

    void Step(Row row, int by)
    {
        Change(row, by);
        Refresh();
    }

    // Buttons are taken from the press itself, like in the rest of the app: a short tap
    // is not missed, a press reported twice counts once, and rebound buttons work
    string Command(InputEvent e)
    {
        int pad = binds.PadCode(e), key = Bindings.KeyCode(e);
        if (pad < 0 && key < 0) return null;
        var action = binds.Action(pad, key);
        var command = key == (int)Key.Escape || pad == (int)JoyButton.B || action == "center" ? "back"
            : key is (int)Key.Enter or (int)Key.KpEnter || pad == (int)JoyButton.A || action == "shoot" ? "accept"
            : key == (int)Key.Pageup || pad == (int)JoyButton.LeftShoulder ? "previous"
            : key == (int)Key.Pagedown || pad == (int)JoyButton.RightShoulder ? "next" : null;
        GD.Print($"settings: {e.AsText()} -> {command}");
        return command;
    }

    void Press(string command)
    {
        ulong now = Time.GetTicksMsec();
        bool again = last.TryGetValue(command, out var before) && now - before < 200;
        last[command] = now;
        if (again) return;
        if (command == "back") { if (list.IsOpen) list.Close(); else Hide(); }
        else if (command == "previous") ShowTab(tab - 1);
        else if (command == "next") ShowTab(tab + 1);
        else if (list.IsOpen) { list.Confirm(); Refresh(); }
        else Activate(shown[at].row);
    }

    // keep Godot's own focus moves and the app out of it; directions are read in _Process
    public override void _Input(InputEvent e)
    {
        if (!Visible || picker.Visible || e is not (InputEventJoypadButton or InputEventJoypadMotion or InputEventKey)) return;
        bool before = DialogButtons.UsingPad;
        DialogButtons.Track(e);
        if (before != DialogButtons.UsingPad) ShowHints();
        GetViewport().SetInputAsHandled();
        if (Command(e) is { } command) Press(command);
    }
}
