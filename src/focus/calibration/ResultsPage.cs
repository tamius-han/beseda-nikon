using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Full screen table of the focus reliability test
public partial class ResultsPage : Control
{
    public Action Save, Close;
    Button save, manual, close;
    Label note;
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

        column.AddChild(Text("Focus reliability test results", 34, HorizontalAlignment.Center));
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
        save = Add("Save calibration", () => Save?.Invoke());
        manual = Add("Save manual calibration", null);
        manual.Disabled = true; // to come
        close = Add("Close", () => Close?.Invoke());
        Hide();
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
    public static void FillTable(GridContainer table, IReadOnlyList<TestRow> rows, Func<int, int, string> running = null)
    {
        int gap = table.GetThemeConstant("v_separation");
        int size = gap <= 1 ? 14 : 18; // compact or not
        foreach (var child in table.GetChildren()) { table.RemoveChild(child); child.QueueFree(); }
        table.AddChild(Text("Test / pause (ms)", size, HorizontalAlignment.Left, true));
        foreach (int pause in Camera.Pauses)
            table.AddChild(Text(pause < 0 ? "none" : $"{pause}", size, HorizontalAlignment.Center, true));
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Gap) // the focus test is set apart: its columns are focus points, not pauses
                for (int i = 0; i < table.Columns; i++) table.AddChild(new Control { CustomMinimumSize = new Vector2(0, 15 - gap) });
            table.AddChild(Text(row.Name, size, HorizontalAlignment.Left));
            for (int i = 0; i < Camera.Pauses.Length; i++)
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
        static string PauseText(int? p) => p switch { null => "none passed", -1 => "no pause", int ms => $"{ms} ms" };
        summary.Text = string.Join("\n", results.Speeds.Select(speed =>
            $"Speed {speed.Step}.  Shortest pause: {PauseText(speed.Pause)}.  Backlash: {speed.Backlash} steps."
            + (speed.FocusPause is int used ? $"  Focus test: {PauseText(used)}." : "")));
        FillTable(grid, Camera.TableRows(results));
        scroll.ScrollVertical = 0;
        note.Text = $"{results.Model}, {results.Lens}.  Numbers are moves of 40 steps: worst error for walks, spread for the rest.  Focus test columns are points 1-5."
            + (results.Stopped == "" ? "" : $"\nStopped early: {results.Stopped}") + $"\nLog: {results.Log}";
        // only a finished test in which some walk did not fail is worth keeping
        save.Disabled = results.Stopped != "" || !results.Speeds.Any(s => Camera.Walked(s)
            && s.Rows[2].Grades.Zip(s.Rows[3].Grades).Any(g => g.First is Grade.Pass or Grade.Warn
                && g.Second is Grade.Pass or Grade.Warn));
        DialogButtons.SetIcon(save, binds.Pad["shoot"]);
        DialogButtons.SetIcon(manual, binds.Pad["auto"]);
        DialogButtons.SetIcon(close, binds.Pad["center"]);
        Show();
    }

    public void Handle(string a)
    {
        if (a == "shoot" && !save.Disabled) Save?.Invoke();
        if (a == "center") Close?.Invoke();
    }
}
