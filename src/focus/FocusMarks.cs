using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// "Set focus positions" mode: the positions list, its L2 options, flags and bar
public partial class FocusMarks : Control
{
    // Steps = lens steps from the near limit (manual mode). Look = middle of the zoomed view.
    // Order = rank when sorted (0 = not sorted); Distance = measured, larger is farther (-1 = unknown)
    public record Mark(Vector2 Point, int Steps, int Zoom, Vector2 Look, char Letter, int Order = 0, int Distance = -1,
        int TransitMs = 5000, int HoldMs = 2000, Ease Ease = Ease.InOut,
        bool Exact = false); // Exact: Distance is good enough to replay
    public readonly List<Mark> Marks = new();
    public SideMenu Side;                      // styles, text size and saved settings
    public Action Picked, SortAsked, ClearAsked;
    public bool Manual;
    public bool Desktop;  // mouse buttons on the list
    public float Inset;   // width of the panel at the left edge
    public Action AddAsked;
    public int Range, LensAt = -1;             // for the manual bar
    PanelContainer list, options, sub;
    VBoxContainer listRows, optionRows, subRows;
    enum Submenu { None, Sort, Zoom, Measure }
    Submenu open;
    int choice; // row in the submenu
    Vector2?[] screen = [];
    int selected, option, held;
    double wait;

    bool FrontFirst => Side.Get("positionsSort", 0) == 1;
    public bool InOptions => options.Visible;
    public Mark Current => !InOptions && !InPull && selected < Marks.Count ? Marks[selected] : null;
    public int Target => Current?.Steps ?? -1;

    public override void _Ready()
    {
        list = GetNode<PanelContainer>("%List");
        options = GetNode<PanelContainer>("%Options");
        listRows = GetNode<VBoxContainer>("%Rows");
        optionRows = GetNode<VBoxContainer>("%OptionRows");
        sub = GetNode<PanelContainer>("%Sub");
        subRows = GetNode<VBoxContainer>("%SubRows");
        BuildPull();
        Hide();
    }

    public void Enter()
    {
        options.Hide();
        pull.Hide();
        editing = false;
        typed = null;
        open = Submenu.None;
        Theme = Side.Theme;
        var back = Side.GetNode<PanelContainer>("%PanelTemplate").GetThemeStylebox("panel");
        foreach (var panel in new[] { list, options, sub, pull })
        {
            panel.AddThemeStyleboxOverride("panel", back);
            panel.CustomMinimumSize = new Vector2(Side.Theme.DefaultFontSize * 15, 0);
        }
        picker ??= ValuePicker.Create(this, back, Side.Normal, Side.Selected);
        picker.Close();
        Show();
        Refresh();
    }

    // one row, looking like a row of the other menus
    HBoxContainer Row(VBoxContainer into, string name, string value, bool chosen, Action clicked, Action hovered = null)
    {
        var line = new PanelContainer();
        line.AddThemeStyleboxOverride("panel", chosen ? Side.Selected : Side.Normal);
        var pair = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        pair.AddChild(new Label { Text = name, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        pair.AddChild(new Label { Text = value });
        pair.AddThemeConstantOverride("separation", 16);
        line.AddChild(pair);
        line.GuiInput += e =>
        {
            // deferred: both usually rebuild the rows
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Callable.From(() => clicked?.Invoke()).CallDeferred();
            if (e is InputEventMouseMotion && hovered != null) Callable.From(hovered).CallDeferred();
        };
        into.AddChild(line);
        return pair;
    }

    Button IconButton(string icon, string hint, Action pressed)
    {
        var button = new Button { Icon = GD.Load<Texture2D>($"res://img/material/{icon}.svg"), TooltipText = hint,
            Flat = true, ExpandIcon = true, FocusMode = FocusModeEnum.None, IconAlignment = HorizontalAlignment.Center };
        float size = Side.Theme.DefaultFontSize * 1.4f;
        button.CustomMinimumSize = new Vector2(size, size);
        // deferred: the rows are rebuilt
        button.Pressed += () => Callable.From(() => { pressed(); Refresh(); }).CallDeferred();
        return button;
    }

    static void Empty(VBoxContainer box)
    {
        foreach (var child in box.GetChildren()) { box.RemoveChild(child); child.QueueFree(); }
    }

    // indices in the order the list shows them: sorted order, unsorted positions last
    List<int> View()
    {
        var all = Enumerable.Range(0, Marks.Count);
        return all.OrderBy(i => Marks[i].Order == 0 ? int.MaxValue : Marks[i].Order).ToList();
    }

    void Refresh()
    {
        Empty(listRows);
        var view = View();
        int first = Math.Max(0, view.IndexOf(selected) - 8); // nine rows fit
        foreach (var i in view.Skip(first).Take(9))
        {
            var m = Marks[i];
            var value = (Manual ? $"focus {m.Steps}  " : "") + (m.Order > 0 ? $"(#{m.Order})" : "");
            var pair = Row(listRows, $"{m.Letter}", value, i == selected,
                () => { selected = i; Refresh(); Picked?.Invoke(); });
            if (!Desktop) continue;
            int mine = i;
            pair.AddChild(IconButton("schedule", "Focus pull", () => { selected = mine; TogglePull(); }));
            pair.AddChild(IconButton("delete", "Remove", () => { selected = mine; Delete(); }));
        }
        if (Marks.Count == 0) Row(listRows, "None yet", "", false, null);
        if (Desktop)
        {
            listRows.AddChild(new Label { Text = "...", HorizontalAlignment = HorizontalAlignment.Center, Modulate = new Color(1, 1, 1, 0.35f) });
            var add = IconButton("add", "Add position", () => AddAsked?.Invoke());
            add.Text = "Add";
            // an expanded icon is drawn over the text: give it a fixed width and its own space
            add.ExpandIcon = false;
            add.IconAlignment = HorizontalAlignment.Left;
            add.AddThemeConstantOverride("icon_max_width", Side.Theme.DefaultFontSize);
            add.AddThemeConstantOverride("h_separation", Side.Theme.DefaultFontSize / 2);
            listRows.AddChild(add);
        }

        Empty(optionRows);
        var names = OptionNames;
        for (int i = 0; i < names.Length; i++)
        {
            int row = i;
            Row(optionRows, names[i], names[i] == ClearAll ? "" : ">", option == i, () => Click(row), () => Hover(row));
        }

        Empty(subRows);
        sub.Visible = InOptions && open != Submenu.None;
        if (sub.Visible)
        {
            sub.GetNode<Label>("Column/Title").Text = open switch
                { Submenu.Sort => SortName, Submenu.Zoom => ZoomName, _ => MeasureName };
            string[] choices = open == Submenu.Sort
                ? new[] { "Back to front", "Front to back" }
                : open == Submenu.Zoom ? new[] { "From near limit", "From last point" }
                : new[] { "Fast", "Accurate" };
            for (int i = 0; i < choices.Length; i++)
            {
                int row = i;
                Row(subRows, choices[i], i == Saved(open) ? "•" : "", choice == i, () => { choice = row; Activate(); });
            }
        }
        RefreshPull();
        list.Visible = !InOptions && !InPull; // the other menus take the list's place
        list.ResetSize();
        options.ResetSize();
        sub.ResetSize();
        pull.ResetSize();
    }

    const string SortName = "Sort positions", ZoomName = "Zoom to next point", ClearAll = "Clear all positions", MeasureName = "Measuring";
    // zooming is only a choice in manual focus mode, measuring only in AF
    string[] OptionNames => Manual ? new[] { SortName, ZoomName, ClearAll } : new[] { SortName, MeasureName, ClearAll };

    // the saved choice of a submenu
    int Saved(Submenu menu) => menu == Submenu.Measure ? Side.Get("measureMode", 1)
        : Side.Get(menu == Submenu.Sort ? "positionsSort" : "zoomFrom", 0);

    void Click(int row) { option = row; open = Submenu.None; Activate(); }

    // the mouse opens a submenu without a click
    void Hover(int row)
    {
        if (!InOptions || option == row && (open != Submenu.None || OptionNames[row] == ClearAll)) return;
        option = row;
        open = Submenu.None;
        if (OptionNames[row] != ClearAll) Activate();
        else Refresh();
    }

    public void ToggleOptions()
    {
        EndEdit();
        pull.Hide();
        options.Visible = !options.Visible;
        open = Submenu.None;
        option = 0;
        Refresh();
    }

    public void CloseOptions() { options.Hide(); open = Submenu.None; Refresh(); }

    // one level up: from a submenu to the options, from the options to the list
    void Up()
    {
        if (open == Submenu.None) { CloseOptions(); return; }
        open = Submenu.None;
        Refresh();
    }

    // A on a row of the options or of a submenu
    public void Activate()
    {
        if (InPull) { ActivatePull(); return; }
        if (open == Submenu.Sort)
        {
            Side.Store("positionsSort", choice);
            open = Submenu.None;
            if (Marks.Count >= 2) SortAsked?.Invoke();
        }
        else if (open == Submenu.Zoom)
        {
            Side.Store("zoomFrom", choice);
            open = Submenu.None;
        }
        else if (open == Submenu.Measure)
        {
            Side.Store("measureMode", choice);
            open = Submenu.None;
        }
        else if (OptionNames[option] == ClearAll) { if (Marks.Count > 0) ClearAsked?.Invoke(); }
        else
        {
            open = OptionNames[option] switch { SortName => Submenu.Sort, ZoomName => Submenu.Zoom, _ => Submenu.Measure };
            choice = Saved(open);
        }
        Refresh();
    }

    // stick and D-pad, called every frame
    public void Step(double delta)
    {
        if (InPull) { PlacePicker(); PullStep(delta); return; }
        int x = 0, y = 0;
        float push = 1;
        if (InOptions)
        {
            var v = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down", 0.3f);
            if (Math.Abs(v.Y) >= Math.Abs(v.X)) y = Math.Sign(v.Y); else x = Math.Sign(v.X);
            push = Math.Min(v.Length(), 1);
        }
        else
        {
            bool Down(Key key, JoyButton button) => Input.IsKeyPressed(key)
                || Input.GetConnectedJoypads().Any(d => Input.IsJoyButtonPressed(d, button));
            y = (Down(Key.Down, JoyButton.DpadDown) ? 1 : 0) - (Down(Key.Up, JoyButton.DpadUp) ? 1 : 0);
            x = (Down(Key.Right, JoyButton.DpadRight) ? 1 : 0) - (Down(Key.Left, JoyButton.DpadLeft) ? 1 : 0);
        }
        // D-pad left is "back" in the options, as in the other menus
        if (InOptions && Input.GetConnectedJoypads().Any(d => Input.IsJoyButtonPressed(d, JoyButton.DpadLeft)))
        {
            if (held != 9) Up(); // one level per press
            held = 9; // and don't move along the bar with the same press
            return;
        }
        int dir = y * 3 + x;
        wait -= delta;
        if (dir == 0) { held = 0; return; }
        if (held == 9 || (dir == held && wait > 0)) return;
        wait = dir != held ? 0.35 : Mathf.Lerp(0.4f, 0.1f, push);
        held = dir;
        if (InOptions)
        {
            if (open == Submenu.None)
            {
                if (y != 0) option = Mathf.PosMod(option + y, OptionNames.Length);
                else if (x > 0 && OptionNames[option] != ClearAll) Activate();
            }
            else if (y != 0) choice = Mathf.PosMod(choice + y, 2);
            else if (x < 0) Up();
            Refresh();
        }
        else if (Marks.Count > 0)
        {
            int before = selected;
            if (y != 0)
            {
                var view = View();
                selected = view[Mathf.PosMod(view.IndexOf(selected) + y, view.Count)];
            }
            else SelectAlongBar(x);
            Refresh();
            if (selected != before) Picked?.Invoke();
        }
    }

    // farthest to closest, whatever order the list is in
    void SelectAlongBar(int by)
    {
        var order = Enumerable.Range(0, Marks.Count).Where(i => Marks[i].Distance >= 0)
            .OrderByDescending(i => Marks[i].Distance).ToList();
        if (order.Count == 0) return;
        int at = order.IndexOf(selected);
        selected = order[at < 0 ? 0 : Math.Clamp(at + by, 0, order.Count - 1)];
    }

    char FreeLetter() => "ABCDEFGHIJKLMNOPQRSTUVWXYZ".FirstOrDefault(c => Marks.All(m => m.Letter != c));

    public void Add(Vector2 point, int steps, int zoom, Vector2 look)
    {
        var letter = FreeLetter();
        if (letter == default) return;
        Marks.Add(new(point, steps, zoom, look, letter, 0, Manual ? steps : -1, Exact: Manual));
        selected = Marks.Count - 1;
        Refresh();
    }

    // put n evenly spaced positions between the two saved ones
    public void Fill(int n)
    {
        if (Marks.Count != 2) return;
        Mark a = Marks[0], b = Marks[1];
        for (int i = 1; i <= n && FreeLetter() != default; i++)
        {
            float t = i / (n + 1f);
            int steps = Mathf.RoundToInt(Mathf.Lerp(a.Steps, b.Steps, t));
            Marks.Insert(i, new(a.Point.Lerp(b.Point, t), steps, a.Zoom, a.Look.Lerp(b.Look, t), FreeLetter(), 0, steps, Exact: true));
        }
        selected = 0;
        Refresh();
    }

    public void Delete()
    {
        if (Current == null) return;
        Marks.RemoveAt(selected);
        Rank(); // close the gap in the numbers
        selected = Math.Clamp(selected, 0, Math.Max(0, Marks.Count - 1));
        Refresh();
    }

    public void Clear()
    {
        Marks.Clear();
        selected = 0;
        pull.Hide();
        editing = false;
        typed = null;
        CloseOptions();
    }

    // B: true if it only closed the options or a submenu
    public bool Back()
    {
        if (InPull) { BackPull(); return true; }
        if (InOptions) { Up(); return true; }
        Hide();
        return false;
    }

    public void SetDistances(int[] distances, bool exact)
    {
        if (distances == null || distances.Length != Marks.Count) return;
        for (int i = 0; i < Marks.Count; i++) Marks[i] = Marks[i] with { Distance = distances[i], Order = 1, Exact = exact };
        Rank();
        Refresh();
    }

    // accurate distances of some positions, without sorting the list
    public void SetMeasured(List<int> which, int[] distances)
    {
        for (int i = 0; i < which.Count; i++)
            Marks[which[i]] = Marks[which[i]] with { Distance = distances[i], Exact = true };
        Rank(); // a list that is sorted already stays in step
    }

    // number the sorted positions in the chosen direction
    void Rank()
    {
        var order = Enumerable.Range(0, Marks.Count).Where(i => Marks[i].Order > 0)
            .OrderBy(i => FrontFirst ? Marks[i].Distance : -Marks[i].Distance).ToArray();
        for (int rank = 0; rank < order.Length; rank++) Marks[order[rank]] = Marks[order[rank]] with { Order = rank + 1 };
    }

    // move the list to the right edge while the focus box is under its usual place;
    // the options stay where they are
    public void Avoid(Rect2? box)
    {
        var panels = GetNode<Control>("Panels");
        var size = panels.GetCombinedMinimumSize();
        var usual = new Rect2(12 + Inset, 200, size);
        bool covered = !InOptions && !InPull && box is { } b && usual.Intersects(b);
        panels.Position = new Vector2(covered ? Size.X - 12 - size.X : 12 + Inset, 200);
    }

    public void Place(Func<Vector2, Vector2?> project)
    {
        screen = Marks.Select(m => project(m.Point)).ToArray();
        QueueRedraw();
    }

    // far on the left, near on the right. Manual: the whole lens range.
    // AF: measured positions relative to each other
    void DrawBar()
    {
        var measured = Marks.Where(m => m.Distance >= 0).ToList();
        if (!Manual && measured.Count < 2) return;
        float left = Size.X * 0.2f, right = Size.X * 0.8f, y = 150;
        var font = ThemeDB.FallbackFont;
        int low = 0, high = Math.Max(Range, 1);
        if (!Manual) (low, high) = (measured.Min(m => m.Distance), measured.Max(m => m.Distance));
        else foreach (var m in measured) high = Math.Max(high, m.Distance);
        float X(int distance) => right - (right - left) * Math.Clamp((distance - low) / (float)Math.Max(1, high - low), 0, 1);

        DrawLine(new Vector2(left, y), new Vector2(right, y), Colors.Black, 10);
        DrawLine(new Vector2(left, y), new Vector2(right, y), Colors.White, 4);
        DrawString(font, new Vector2(left - 60, y + 7), "FAR", fontSize: 20);
        DrawString(font, new Vector2(right + 16, y + 7), "NEAR", fontSize: 20);
        foreach (var m in measured)
        {
            float x = X(m.Distance);
            var color = selected < Marks.Count && Marks[selected] == m ? new Color(1, 0.8f, 0) : Colors.White;
            DrawLine(new Vector2(x, y - 14), new Vector2(x, y + 14), color, 3);
            DrawString(font, new Vector2(x - 6, y - 18), $"{m.Letter}", fontSize: 20, modulate: color);
        }
        if (!Manual || LensAt < 0) return;
        float at = X(LensAt); // where the lens is now
        DrawColoredPolygon(new[] { new Vector2(at, y + 6), new Vector2(at - 9, y + 22), new Vector2(at + 9, y + 22) }, new Color(1, 0.8f, 0));
    }

    public override void _Draw()
    {
        DrawBar();
        for (int i = 0; i < Math.Min(screen.Length, Marks.Count); i++)
        {
            if (screen[i] is not { } at) continue;
            var color = i == selected ? new Color(1, 0.8f, 0) : Colors.White;
            DrawLine(at, at + new Vector2(0, -40), Colors.Black, 5);
            DrawLine(at, at + new Vector2(0, -40), color, 2);
            DrawRect(new Rect2(at + new Vector2(0, -66), new Vector2(40, 28)), color);
            DrawString(ThemeDB.FallbackFont, at + new Vector2(10, -44), $"{Marks[i].Letter}", fontSize: 22, modulate: Colors.Black);
        }
    }
}
