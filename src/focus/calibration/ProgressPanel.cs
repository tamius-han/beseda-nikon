using Godot;
using System;

// Shown while the focus reliability test runs
public partial class ProgressPanel : CenterContainer
{
    public Func<TestProgress> Source;
    public Action Close; // cancels the test
    Button close;
    Label name, percent, times;
    Bar bar;
    GridContainer table;
    TestProgress shown; // the table is rebuilt only when this changes

    // one segment per test and pause, in the colour of its result
    partial class Bar : Control
    {
        public TestProgress Progress;

        public override void _Draw()
        {
            DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.25f, 0.25f, 0.25f));
            if (Progress == null) return;
            float width = Size.X / Progress.Segments.Length;
            for (int i = 0; i < Progress.Segments.Length; i++)
            {
                var grade = Progress.Segments[i];
                if (grade != Grade.Blank)
                    DrawRect(new Rect2(i * width, 0, width - 1, Size.Y), ResultsPage.ColorOf(grade));
                else if (i == Progress.Current)
                    DrawRect(new Rect2(i * width, 0, (width - 1) * Progress.Fraction, Size.Y), Colors.White);
            }
        }
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        var panel = new PanelContainer();
        var box = new StyleBoxFlat { BgColor = new Color(0.1f, 0.1f, 0.1f, 0.92f) };
        box.SetCornerRadiusAll(10);
        box.SetContentMarginAll(12);
        panel.AddThemeStyleboxOverride("panel", box);
        AddChild(panel);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(640, 0) };
        column.AddThemeConstantOverride("separation", 4);
        panel.AddChild(column);
        Label Line(int size = 20, string text = "")
        {
            var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
            label.AddThemeFontSizeOverride("font_size", size);
            column.AddChild(label);
            return label;
        }
        var title = Line(22, "Focus reliability test");
        // in the title's line, so that the window gets no taller
        close = new Button { Text = "Close", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand };
        var flat = new StyleBoxEmpty();
        flat.SetContentMarginAll(4);
        foreach (var state in new[] { "normal", "hover", "pressed" }) close.AddThemeStyleboxOverride(state, flat);
        var grey = new Color(0.6f, 0.6f, 0.6f);
        close.AddThemeColorOverride("font_color", grey);
        close.AddThemeColorOverride("font_hover_color", Colors.White);
        close.AddThemeColorOverride("font_pressed_color", grey);
        close.AddThemeFontSizeOverride("font_size", 14);
        close.AddThemeConstantOverride("icon_max_width", 20);
        close.AddThemeConstantOverride("h_separation", 6);
        close.Pressed += () => Close?.Invoke();
        title.AddChild(close);
        close.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight, LayoutPresetMode.Minsize);
        close.GrowHorizontal = GrowDirection.Begin; // the icon widens it to the left
        name = Line();
        column.AddChild(bar = new Bar { CustomMinimumSize = new Vector2(0, 26) });
        // on top of the bar, outlined so that it reads on every colour
        percent = new Label { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        percent.AddThemeFontSizeOverride("font_size", 20);
        percent.AddThemeColorOverride("font_outline_color", Colors.Black);
        percent.AddThemeConstantOverride("outline_size", 8);
        percent.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        bar.AddChild(percent);
        times = Line();
        column.AddChild(table = ResultsPage.Table(true));
        ResultsPage.FillTable(table, EmptyRows());
        Hide();
    }

    // the pad button that does the same
    public void ShowCloseIcon(int code) => DialogButtons.SetIcon(close, code);

    // 7s, 5m 07s, 1h 05m 07s
    static string Time(long ms, bool seconds)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        int hours = (int)t.TotalHours;
        var tail = seconds ? $" {t.Seconds:00}s" : "";
        return hours > 0 ? $"{hours}h {t.Minutes:00}m{tail}"
            : t.Minutes > 0 ? $"{t.Minutes}m{tail}"
            : $"{t.Seconds}s";
    }

    // before the first run: the names, nothing tested yet
    static TestRow[] EmptyRows() => Camera.TableRows(null);

    public override void _Process(double delta)
    {
        if (!Visible) return;
        var p = Source?.Invoke();
        bar.Progress = p;
        bar.QueueRedraw();
        name.Text = p?.Name ?? "preparing...";
        percent.Text = $"{p?.Percent ?? 0}%";
        if (p != shown)
        {
            shown = p;
            ResultsPage.FillTable(table, p?.Rows ?? EmptyRows(), p == null ? null : (r, i) =>
                i == p.Column && Array.IndexOf(p.Running, r) >= 0 ? $"{p.Run}/{p.Reps}" : null);
        }
        if (p == null) { times.Text = ""; return; }
        long now = System.Environment.TickCount64, left = p.Left - (now - p.At);
        times.Text = $"Elapsed: {Time(now - p.Started, true)}      ETA: {Time(left, left < 600_000)}";
    }
}
