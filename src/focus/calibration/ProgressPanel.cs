using Godot;
using System;

// Shown while the focus reliability test runs
public partial class ProgressPanel : CenterContainer
{
    public Func<TestProgress> Source;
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
        box.SetContentMarginAll(24);
        panel.AddThemeStyleboxOverride("panel", box);
        AddChild(panel);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(640, 0) };
        column.AddThemeConstantOverride("separation", 8);
        panel.AddChild(column);
        Label Line(int size = 20, string text = "")
        {
            var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
            label.AddThemeFontSizeOverride("font_size", size);
            column.AddChild(label);
            return label;
        }
        Line(30, "Focus reliability test");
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
        column.AddChild(table = ResultsPage.Table());
        ResultsPage.FillTable(table, EmptyRows());
        Hide();
    }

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
    static TestRow[] EmptyRows() => Array.ConvertAll(Camera.TestNames, n => new TestRow { Name = n });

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
