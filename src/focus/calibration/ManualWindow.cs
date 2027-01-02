using Godot;
using System;
using System.Linq;
using System.Text.RegularExpressions;

// Manual calibration: safe pause per speed, the tests, and saving them as a profile
public partial class ManualWindow : Control
{
    static readonly int[] Pauses = [.. Enumerable.Range(0, 21), 25, 30, 35, 40, 45, 50, 60, 70, 80, 90, 100,
        110, 120, 130, 140, 150, 160, 170, 180, 190, 200];
    Camera cam;
    SideMenu app;
    Action<int[]> run;
    TestResults results;     // the last run, null once a pause has been changed
    readonly Button[] rows = new Button[4], buttons = new Button[4]; // run, save as new, update, close
    GridContainer table;
    Label note;
    Control naming;
    LineEdit name;
    int row, column;         // row 4 = the buttons
    Vector2I held;
    double repeat;
    ulong opened;

    public static ManualWindow Create(Camera cam, SideMenu app, Action<int[]> run)
    {
        var w = new ManualWindow { cam = cam, app = app, run = run, Visible = false };
        w.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var back = new ColorRect { Color = new Color(0.08f, 0.08f, 0.08f) };
        back.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        w.AddChild(back);
        var column = new VBoxContainer();
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 16);
        w.AddChild(column);
        column.AddChild(new Label { Text = "Manual calibration", HorizontalAlignment = HorizontalAlignment.Center });
        for (int i = 0; i < 4; i++)
        {
            int n = i;
            w.rows[i] = new Button { FocusMode = FocusModeEnum.None };
            w.rows[i].Pressed += () => { w.row = n; w.Change(1); };
            column.AddChild(w.rows[i]);
        }
        var line = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        column.AddChild(line);
        string[] names = ["Run tests", "Save as new", "Update profile", "Close"];
        for (int i = 0; i < 4; i++)
        {
            int n = i;
            w.buttons[i] = new Button { Text = names[i], FocusMode = FocusModeEnum.None };
            w.buttons[i].Pressed += () => { (w.row, w.column) = (4, n); w.Activate(); };
            line.AddChild(w.buttons[i]);
        }
        column.AddChild(w.note = new Label { HorizontalAlignment = HorizontalAlignment.Center });
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddChild(scroll);
        scroll.AddChild(w.table = new GridContainer { SizeFlagsHorizontal = SizeFlags.ShrinkCenter | SizeFlags.Expand });

        var centre = new CenterContainer();
        centre.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = new PanelContainer();
        var box = new VBoxContainer();
        box.AddChild(new Label { Text = "Name of the new profile" });
        box.AddChild(w.name = new LineEdit { MaxLength = 32, CustomMinimumSize = new Vector2(480, 0) });
        var answers = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        foreach (var (text, action) in new (string, Action)[] { ("Save", w.SaveNew), ("Cancel", () => w.naming.Hide()) })
        {
            var b = new Button { Text = text, FocusMode = FocusModeEnum.None };
            b.Pressed += action;
            answers.AddChild(b);
        }
        box.AddChild(answers);
        panel.AddChild(box);
        centre.AddChild(panel);
        w.AddChild(w.naming = centre);
        w.name.TextSubmitted += _ => w.SaveNew();
        centre.Hide();
        return w;
    }

    static string Key_(int speed) => $"manualPause{speed}";
    int Pause(int i) => app.Get(Key_(Camera.Speeds[i]), 200);

    // the profile in use, if it is one of the user's manual ones
    string Current => cam.ActiveProfile is { } f && !f.StartsWith("res://") && System.IO.Path.GetFileName(f).StartsWith("v1-manual-") ? f : null;

    public void Open(TestResults finished = null)
    {
        results = finished;
        opened = Time.GetTicksMsec();
        held = Vector2I.Zero;
        repeat = double.MaxValue;
        (row, column) = (finished == null ? 0 : 4, finished == null ? 0 : 1);
        naming.Hide();
        foreach (var child in table.GetChildren()) { table.RemoveChild(child); child.QueueFree(); }
        if (finished != null) ResultsPage.FillTable(table, Camera.ManualRows(finished), null, Camera.ManualColumns(finished));
        Show();
        Refresh();
    }

    void Refresh()
    {
        for (int i = 0; i < 4; i++) rows[i].Text = $"Safe pause, speed {Camera.Speeds[i]}:   <  {Pause(i)} ms  >";
        bool tested = results != null && results.Speeds.Any(Camera.Tried);
        buttons[1].Disabled = !tested;
        buttons[2].Disabled = !tested || Current == null;
        for (int i = 0; i < 4; i++) rows[i].Modulate = i == row ? new Color(0.5f, 0.7f, 1) : Colors.White;
        for (int i = 0; i < 4; i++) buttons[i].Modulate = row == 4 && i == column ? new Color(0.5f, 0.7f, 1) : Colors.White;
        note.Text = (Current == null ? "No manual profile in use" : $"Manual profile in use: {Camera.ProfileName(Current)}")
            + (tested ? "" : ".  Run the tests to save.")
            + (results is { Stopped: not "" } ? $"  Stopped early: {results.Stopped}" : "");
    }

    void Change(int by)
    {
        int at = Array.IndexOf(Pauses, Pauses.MinBy(p => Math.Abs(p - Pause(row))));
        app.Store(Key_(Camera.Speeds[row]), Pauses[Math.Clamp(at + by, 0, Pauses.Length - 1)]);
        results = null; // what was tested no longer matches
        Refresh();
    }

    void Activate()
    {
        if (row < 4) return;
        if (buttons[column].Disabled) return;
        if (column == 0) { Hide(); run(Enumerable.Range(0, 4).Select(Pause).ToArray()); }
        else if (column == 1) Ask();
        else if (column == 2) Save(Current);
        else Hide();
    }

    // manual-1, or one past the highest number there is for this lens
    void Ask()
    {
        int highest = Camera.LensProfiles(results.Model, results.Lens)
            .Select(p => Regex.Match(p.Label, @"^manual-(\d+)$"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
        name.Text = $"manual-{highest + 1}";
        naming.Show();
        name.GrabFocus();
        name.SelectAll();
        if (OS.GetEnvironment("SteamDeck") == "1") OS.ShellOpen("steam://open/keyboard");
    }

    void SaveNew()
    {
        var text = name.Text.Trim();
        if (!naming.Visible || text == "") return;
        naming.Hide();
        name.ReleaseFocus();
        Save(Camera.CalibrationFile(results.Model, results.Lens, "manual", text));
    }

    void Save(string file)
    {
        try
        {
            cam.SaveCalibration(file, results);
            cam.SelectProfile(file, results.Model, results.Lens);
            Refresh();
            note.Text = $"Saved: {Camera.ProfileName(file)}";
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { note.Text = $"Not saved: {e.Message}"; }
    }

    public override void _Process(double delta)
    {
        if (!Visible || naming.Visible) return;
        var dir = Vector2I.Zero;
        bool Down(Key key, JoyButton b) => Input.IsKeyPressed(key) || Input.GetConnectedJoypads().Any(d => Input.IsJoyButtonPressed(d, b));
        dir.X = (Down(Key.Right, JoyButton.DpadRight) ? 1 : 0) - (Down(Key.Left, JoyButton.DpadLeft) ? 1 : 0);
        if (dir.X == 0) dir.Y = (Down(Key.Down, JoyButton.DpadDown) ? 1 : 0) - (Down(Key.Up, JoyButton.DpadUp) ? 1 : 0);
        foreach (int pad in Input.GetConnectedJoypads())
        {
            var v = new Vector2(Input.GetJoyAxis(pad, JoyAxis.LeftX), Input.GetJoyAxis(pad, JoyAxis.LeftY));
            if (dir == Vector2I.Zero && v.Length() > 0.5f)
                dir = Math.Abs(v.X) > Math.Abs(v.Y) ? new(Math.Sign(v.X), 0) : new(0, Math.Sign(v.Y));
        }
        if (dir != held) (held, repeat) = (dir, 0.5);
        else if (dir == Vector2I.Zero || (repeat -= delta) > 0) return;
        else repeat = 0.12;
        if (dir.Y != 0) row = Mathf.PosMod(row + dir.Y, 5);
        else if (dir.X != 0 && row < 4) { Change(dir.X); return; }
        else if (dir.X != 0) column = Mathf.PosMod(column + dir.X, 4);
        Refresh();
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible) return;
        var pad = e is InputEventJoypadButton { Pressed: true } j ? j.ButtonIndex : JoyButton.Invalid;
        var key = e is InputEventKey { Pressed: true, Echo: false } k ? k.Keycode : Key.None;
        if (naming.Visible)
        {
            // the keyboard belongs to the text field; Enter reaches it as a submit
            if (pad == JoyButton.A) SaveNew();
            else if (pad == JoyButton.B || key == Key.Escape) { naming.Hide(); name.ReleaseFocus(); }
            else if (e is InputEventKey) return;
        }
        else if (Time.GetTicksMsec() - opened > 250) // not another copy of the press that opened it
        {
            if (pad == JoyButton.A || key is Key.Enter or Key.Space) { opened = Time.GetTicksMsec() - 50; Activate(); }
            else if (pad == JoyButton.B || key is Key.Escape or Key.C) Hide();
        }
        GetViewport().SetInputAsHandled();
    }
}
