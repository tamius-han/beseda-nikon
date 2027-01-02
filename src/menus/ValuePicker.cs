using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// what a menu row can be set to
public record Choices(string[] Names, int Current, Action<int> Pick);

// The list of values beside a menu row. Up/down and A work it from the menu that
// opened it; the mouse can click a value or scroll with the wheel.
public partial class ValuePicker : PanelContainer
{
    const int MaxRows = 12;
    StyleBox normal, selected;
    Label title;
    VBoxContainer list;
    Choices choices;
    int at, top;

    public bool IsOpen => choices != null;

    public static ValuePicker Create(Control owner, StyleBox back, StyleBox normal, StyleBox selected)
    {
        var picker = new ValuePicker { normal = normal, selected = selected, TopLevel = true, ZIndex = 1, Visible = false };
        picker.AddThemeStyleboxOverride("panel", back);
        var column = new VBoxContainer();
        picker.AddChild(column);
        column.AddChild(picker.title = new Label());
        column.AddChild(picker.list = new VBoxContainer());
        owner.AddChild(picker);
        return picker;
    }

    public void Open(string name, Choices from)
    {
        title.Text = name;
        choices = from;
        at = Math.Max(0, from.Current);
        top = at - Rows() / 2; // the current value in the middle
        Draw();
        Show();
    }

    public void Close()
    {
        choices = null;
        Hide();
    }

    // the value or the list may change while open: follow it
    public void Sync(Choices from)
    {
        if (!IsOpen) return;
        bool moved = from.Current != choices.Current, changed = moved || !from.Names.SequenceEqual(choices.Names);
        choices = from;
        if (!changed) return;
        if (moved) { at = Math.Max(0, from.Current); Follow(); }
        Draw();
    }

    public void Move(int by)
    {
        at = Math.Clamp(at + by, 0, choices.Names.Length - 1);
        Follow();
        Draw();
    }

    public void Confirm() => Pick(at);

    void Pick(int index)
    {
        var picked = choices;
        Close();
        picked.Pick(index);
    }

    // as many as fit on the screen
    int Rows()
    {
        float row = GetThemeDefaultFontSize() * 1.4f + 8;
        return Math.Clamp((int)((GetViewportRect().Size.Y - 100) / row), 3, MaxRows);
    }

    void Follow() => top = Math.Clamp(top, at - Rows() + 1, at);

    void Draw()
    {
        foreach (var child in list.GetChildren()) { list.RemoveChild(child); child.QueueFree(); }
        int rows = Rows(), count = choices.Names.Length;
        at = Math.Clamp(at, 0, Math.Max(0, count - 1));
        top = Math.Clamp(top, 0, Math.Max(0, count - rows));
        for (int i = top; i < Math.Min(count, top + rows); i++)
        {
            int index = i;
            var line = new PanelContainer();
            line.AddThemeStyleboxOverride("panel", i == at ? Tight(selected) : Tight(normal));
            var pair = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            pair.AddThemeConstantOverride("separation", 16);
            pair.AddChild(new Label { Text = choices.Names[i], SizeFlagsHorizontal = SizeFlags.ExpandFill });
            // the current value, and whether there is more above or below
            var mark = i == choices.Current ? "•" : (i == top && top > 0) ? "▲" : (i == top + rows - 1 && i < count - 1) ? "▼" : " ";
            pair.AddChild(new Label { Text = mark, CustomMinimumSize = new Vector2(16, 0) });
            line.AddChild(pair);
            line.GuiInput += e =>
            {
                if (e is InputEventMouseMotion && at != index) { at = index; Callable.From(Redraw).CallDeferred(); }
                if (e is InputEventMouseButton { Pressed: true } button)
                {
                    if (button.ButtonIndex == MouseButton.Left) Callable.From(() => { if (IsOpen) Pick(index); }).CallDeferred();
                    int wheel = button.ButtonIndex == MouseButton.WheelDown ? 1 : button.ButtonIndex == MouseButton.WheelUp ? -1 : 0;
                    if (wheel != 0) { top += wheel; Callable.From(Redraw).CallDeferred(); }
                    AcceptEvent();
                }
            };
            list.AddChild(line);
        }
        ResetSize();
    }

    void Redraw() { if (IsOpen) Draw(); }

    // rows of a long list sit closer than menu rows
    static StyleBox Tight(StyleBox from)
    {
        var box = (StyleBox)from.Duplicate();
        box.ContentMarginTop = box.ContentMarginBottom = 4;
        return box;
    }

    // over or under a button of a bar
    public void Place(Rect2 from, bool above)
    {
        if (!IsOpen) return;
        CustomMinimumSize = new Vector2(GetThemeDefaultFontSize() * 9, 0);
        var screen = GetViewportRect().Size;
        Position = new Vector2(Math.Clamp(from.Position.X, 0, Math.Max(0, screen.X - Size.X)),
            above ? Math.Max(0, from.Position.Y - Size.Y - 4) : from.End.Y + 4);
    }

    // right of the menu, level with its row; on the left if there is no room
    public void Beside(Rect2 menu, float rowTop)
    {
        if (!IsOpen) return;
        CustomMinimumSize = new Vector2(GetThemeDefaultFontSize() * 9, 0);
        var screen = GetViewportRect().Size;
        float x = menu.End.X + 8;
        if (x + Size.X > screen.X - 8) x = Math.Max(8, menu.Position.X - Size.X - 8);
        GlobalPosition = new Vector2(x, Math.Clamp(rowTop, 8, Math.Max(8, screen.Y - Size.Y - 8)));
    }
}
