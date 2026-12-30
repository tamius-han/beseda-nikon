using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Full screen table of the calibration results
public partial class ResultsPage : Control
{
    public Action Save, Close;
    public Action<string> SaveNamed; // manual results are saved under a name
    Button save, close;
    bool manual;
    Control naming;
    LineEdit profile;
    Button confirm, cancel;
    Label title, note;
    Label summary; // per speed
    GridContainer grid;
    ScrollContainer scroll;
    static readonly FontVariation Bold = new() { VariationEmbolden = 0.8f };

    public static Color ColorOf(Grade grade) => new(grade switch
        { Grade.Pass => "#3ecea8", Grade.Warn => "#ffff44", Grade.Fail => "#ff0000", _ => "#460075" });

    // drawn, so that it does not depend on the font having the symbols
    partial class Mark : Control
    {
        public Grade Grade;

        public override void _Draw()
        {
            var color = ColorOf(Grade);
            void Line(float x1, float y1, float x2, float y2) => DrawLine(new(x1, y1), new(x2, y2), color, 4, true);
            if (Grade == Grade.Pass) { Line(2, 10, 7, 15); Line(6, 15, 16, 3); }
            else if (Grade == Grade.Warn) { Line(9, 2, 9, 11); Line(9, 14, 9, 18); }
            else { Line(3, 3, 15, 15); Line(15, 3, 3, 15); }
        }
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var back = new ColorRect { Color = new Color(0.1f, 0.1f, 0.1f) };
        back.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(back);
        var column = new VBoxContainer();
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 24);
        column.AddThemeConstantOverride("separation", 20);
        AddChild(column);

        column.AddChild(title = Text("", 34, HorizontalAlignment.Center));
        note = Text("", 18, HorizontalAlignment.Center);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(note);
        scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddChild(scroll);
        var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 16);
        scroll.AddChild(content);
        content.AddChild(summary = Text("", 18, HorizontalAlignment.Center));
        content.AddChild(grid = Table());

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 24);
        column.AddChild(buttons);
        Button Add(string text, Action pressed)
        {
            var button = new Button { Text = text, FocusMode = FocusModeEnum.None };
            DialogButtons.Outline(button, Colors.White);
            button.Pressed += () => pressed?.Invoke();
            buttons.AddChild(button);
            return button;
        }
        save = Add("Save calibration", OnSave);
        close = Add("Close", () => Close?.Invoke());
        BuildNaming();
        Hide();
    }

    // asks for the name of a manual profile, over the table
    void BuildNaming()
    {
        var centre = new CenterContainer();
        centre.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = new PanelContainer();
        var box = new StyleBoxFlat { BgColor = new Color(0.16f, 0.16f, 0.16f) };
        box.SetCornerRadiusAll(10);
        box.SetContentMarginAll(20);
        panel.AddThemeStyleboxOverride("panel", box);
        centre.AddChild(panel);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 16);
        panel.AddChild(column);
        column.AddChild(Text("Name of the calibration profile", 24, HorizontalAlignment.Center));
        profile = new LineEdit { MaxLength = 32, CustomMinimumSize = new Vector2(520, 0) };
        profile.AddThemeFontSizeOverride("font_size", 24);
        profile.TextSubmitted += _ => Confirm();
        profile.GuiInput += e =>
        {
            if (e is InputEventKey { Pressed: true, Keycode: Key.Escape }) { profile.AcceptEvent(); Cancel(); }
        };
        column.AddChild(profile);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 24);
        column.AddChild(buttons);
        Button Add(string text, Action pressed)
        {
            var button = new Button { Text = text, FocusMode = FocusModeEnum.None };
            DialogButtons.Outline(button, Colors.White);
            button.Pressed += pressed;
            buttons.AddChild(button);
            return button;
        }
        confirm = Add("Save", Confirm);
        cancel = Add("Cancel", Cancel);
        naming = centre;
        naming.Hide();
        AddChild(naming);
    }

    void OnSave()
    {
        if (!manual) { Save?.Invoke(); return; }
        profile.Text = DateTime.Now.ToString("yyyy-MM-dd HH.mm");
        naming.Show();
        profile.GrabFocus();
        profile.SelectAll(); // typing replaces the suggestion
        // the Steam Deck has no keyboard of its own
        if (OS.GetEnvironment("SteamDeck") == "1") OS.ShellOpen("steam://open/keyboard");
    }

    void Confirm()
    {
        var name = profile.Text.Trim();
        if (!naming.Visible || name == "") return;
        Cancel();
        SaveNamed?.Invoke(name);
    }

    void Cancel()
    {
        profile.ReleaseFocus();
        naming.Hide();
    }

    static Label Text(string text, int size, HorizontalAlignment align, bool header = false)
    {
        var label = new Label { Text = text, HorizontalAlignment = align };
        label.AddThemeFontSizeOverride("font_size", size);
        if (header) label.AddThemeFontOverride("font", Bold);
        return label;
    }

    // compact: every row has to fit on the screen at once
    public static GridContainer Table(bool compact = false)
    {
        var table = new GridContainer { Columns = 1 + Camera.Pauses.Length, SizeFlagsHorizontal = SizeFlags.ShrinkCenter | SizeFlags.Expand };
        table.AddThemeConstantOverride("h_separation", 14);
        table.AddThemeConstantOverride("v_separation", compact ? 1 : 8);
        return table;
    }

    // running: text for a cell that is being tested right now, else null
    public static void FillTable(GridContainer table, IReadOnlyList<TestRow> rows, Func<int, int, string> running = null,
        string[] columns = null)
    {
        var heads = columns ?? Array.ConvertAll(Camera.Pauses, p => p < 0 ? "none" : $"{p}");
        int gap = table.GetThemeConstant("v_separation");
        int size = gap <= 1 ? 14 : 18; // compact or not
        foreach (var child in table.GetChildren()) { table.RemoveChild(child); child.QueueFree(); }
        table.Columns = 1 + heads.Length;
        table.AddChild(Text(columns == null ? "Test / pause (ms)" : "Test / speed", size, HorizontalAlignment.Left, true));
        foreach (var head in heads) table.AddChild(Text(head, size, HorizontalAlignment.Center, true));
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Gap) // the focus test is set apart: its columns are focus points, not pauses
                for (int i = 0; i < table.Columns; i++) table.AddChild(new Control { CustomMinimumSize = new Vector2(0, 15 - gap) });
            table.AddChild(Text(row.Name, size, HorizontalAlignment.Left));
            for (int i = 0; i < heads.Length; i++)
            {
                var cell = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, CustomMinimumSize = new Vector2(50, 0) };
                var grade = row.Grades[i];
                if (running?.Invoke(r, i) is { } count)
                    cell.AddChild(Text(count, size, HorizontalAlignment.Center));
                else
                {
                    if (grade is Grade.Pass or Grade.Warn or Grade.Fail && row.Spreads[i] >= 0)
                        cell.AddChild(Text($"{row.Spreads[i]}", size, HorizontalAlignment.Center));
                    if (grade != Grade.Blank) cell.AddChild(new Mark { Grade = grade, CustomMinimumSize = new Vector2(18, 20) });
                }
                table.AddChild(cell);
            }
        }
    }

    // stick, D-pad or arrows: the tables do not all fit on the screen
    public override void _Process(double delta)
    {
        if (Visible) scroll.ScrollVertical += (int)Math.Round(Input.GetAxis("ui_up", "ui_down") * 900 * delta);
    }

    public void Fill(TestResults results, Bindings binds)
    {
        manual = results.Kind == "manual";
        title.Text = manual ? "Manual calibration results" : "Calibration results";
        static string PauseText(int? p) => p switch { null => "none passed", -1 => "no pause", int ms => $"{ms} ms" };
        if (manual)
        {
            summary.Text = "";
            FillTable(grid, Camera.ManualRows(results), null, Camera.ManualColumns(results));
        }
        else
        {
            summary.Text = string.Join("\n", results.Speeds.Select(speed =>
                $"Speed {speed.Step}.  Shortest pause: {PauseText(speed.Pause)}.  Backlash: {speed.Backlash} steps."
                + (speed.FocusPause is int used ? $"  Focus test: {PauseText(used)}." : "")));
            FillTable(grid, Camera.TableRows(results));
        }
        scroll.ScrollVertical = 0;
        note.Text = $"{results.Model}, {results.Lens}.  Numbers are moves of 40 steps: worst error for walks, spread for the rest."
            + (manual ? "" : "  Focus test columns are points 1-5.")
            + (results.Stopped == "" ? "" : $"\nStopped early: {results.Stopped}") + $"\nLog: {results.Log}";
        // manual: pass or fail, it can be kept. Automatic: only a finished test in which some walk did not fail
        save.Disabled = manual ? !results.Speeds.Any(Camera.Tried)
            : results.Stopped != "" || !results.Speeds.Any(s => Camera.Walked(s)
                && s.Rows[2].Grades.Zip(s.Rows[3].Grades).Any(g => g.First is Grade.Pass or Grade.Warn
                    && g.Second is Grade.Pass or Grade.Warn));
        naming.Hide();
        DialogButtons.SetIcon(save, binds.Pad["shoot"]);
        DialogButtons.SetIcon(close, binds.Pad["center"]);
        DialogButtons.SetIcon(confirm, binds.Pad["shoot"]);
        DialogButtons.SetIcon(cancel, binds.Pad["center"]);
        Show();
    }

    public void Handle(string a)
    {
        if (naming.Visible)
        {
            if (a == "shoot") Confirm();
            if (a == "center") Cancel();
            return;
        }
        if (a == "shoot" && !save.Disabled) OnSave();
        if (a == "center") Close?.Invoke();
    }
}
