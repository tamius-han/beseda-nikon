using Godot;
using System;
using System.Collections.Generic;

// "Set focus positions" mode: numbered flags on the picture and a list on the left
public partial class FocusMarks : Control
{
    // Steps = lens steps from the near limit
    public record Mark(Vector2 Point, int Steps, int Zoom);
    public readonly List<Mark> Marks = new();
    PanelContainer list;
    Label rows;
    Vector2?[] screen = [];
    public int Range, LensAt = -1; // for the bar
    int selected;

    public override void _Ready()
    {
        list = GetNode<PanelContainer>("%List");
        rows = GetNode<Label>("%Rows");
        Hide();
    }

    public bool Manual; // manual positions have a distance, AF ones are spots
    public void Enter() { Show(); list.Show(); Refresh(); }

    public void Add(Vector2 point, int steps, int zoom)
    {
        Marks.Add(new(point, steps, zoom));
        selected = Marks.Count - 1;
        Refresh();
    }

    // put n evenly spaced positions between the two saved ones
    public void Fill(int n)
    {
        if (Marks.Count != 2) return;
        Mark a = Marks[0], b = Marks[1];
        for (int i = 1; i <= n; i++)
        {
            float t = i / (n + 1f);
            Marks.Insert(i, new(a.Point.Lerp(b.Point, t), Mathf.RoundToInt(Mathf.Lerp(a.Steps, b.Steps, t)), a.Zoom));
        }
        selected = 0;
        Refresh();
    }

    public void Delete()
    {
        if (Marks.Count == 0) return;
        Marks.RemoveAt(selected);
        selected = Math.Clamp(selected, 0, Math.Max(0, Marks.Count - 1));
        Refresh();
    }

    public void Select(int by)
    {
        list.Show();
        if (Marks.Count > 0) selected = Mathf.PosMod(selected + by, Marks.Count);
        Refresh();
    }

    // where the lens should go for the selected position
    public int Target => Marks.Count == 0 ? -1 : Marks[selected].Steps;
    public Mark Current => Marks.Count == 0 ? null : Marks[selected];

    // D-pad left/right: the next position along the bar (+1 = right = closer)
    public void SelectAlongBar(int by)
    {
        list.Show();
        var order = new List<int>();
        for (int i = 0; i < Marks.Count; i++) order.Add(i);
        order.Sort((a, b) => Marks[b].Steps.CompareTo(Marks[a].Steps)); // farthest first
        if (order.Count > 0) selected = order[Math.Clamp(order.IndexOf(selected) + by, 0, order.Count - 1)];
        Refresh();
    }

    // the lens's focus range: far on the left, near on the right
    void DrawBar()
    {
        if (!Manual) return;
        float left = 470, right = Size.X - 80, y = 100; // right of the list
        var font = ThemeDB.FallbackFont;
        int range = Math.Max(Range, 1);
        foreach (var mark in Marks) range = Math.Max(range, mark.Steps);
        float X(int steps) => right - (right - left) * Math.Clamp(steps / (float)range, 0, 1);

        DrawLine(new Vector2(left, y), new Vector2(right, y), Colors.Black, 10);
        DrawLine(new Vector2(left, y), new Vector2(right, y), Colors.White, 4);
        DrawString(font, new Vector2(left - 60, y + 7), "FAR", fontSize: 20);
        DrawString(font, new Vector2(right + 12, y + 7), "NEAR", fontSize: 20);
        if (Range == 0) DrawString(font, new Vector2(left, y + 44), "range not measured yet", fontSize: 18);

        for (int i = 0; i < Marks.Count; i++)
        {
            float x = X(Marks[i].Steps);
            var color = i == selected ? new Color(1, 0.8f, 0) : Colors.White;
            DrawLine(new Vector2(x, y - 14), new Vector2(x, y + 14), Colors.Black, 7);
            DrawLine(new Vector2(x, y - 14), new Vector2(x, y + 14), color, 3);
            DrawString(font, new Vector2(x - 6, y - 18), $"{i + 1}", fontSize: 20, modulate: color);
        }
        if (LensAt < 0) return;
        float at = X(LensAt); // where the lens is now
        DrawColoredPolygon(new[] { new Vector2(at, y + 6), new Vector2(at - 9, y + 22), new Vector2(at + 9, y + 22) }, new Color(1, 0.8f, 0));
    }

    public void Back() => Hide();

    void Refresh()
    {
        var text = "Current positions\n" + (Marks.Count == 0 ? "none yet - press A" : "");
        int first = Math.Max(0, selected - 9); // ten rows fit
        for (int i = first; i < Math.Min(Marks.Count, first + 10); i++)
            text += $"{(i == selected ? ">" : "  ")} Position {i + 1}   {(Manual ? $"focus {Marks[i].Steps}" : $"zoom {Marks[i].Zoom}")}\n";
        rows.Text = text;
        list.ResetSize();
    }

    public void Place(Func<Vector2, Vector2?> project)
    {
        screen = new Vector2?[Marks.Count];
        for (int i = 0; i < Marks.Count; i++) screen[i] = project(Marks[i].Point);
        QueueRedraw();
    }

    public override void _Draw()
    {
        DrawBar();
        for (int i = 0; i < screen.Length; i++)
        {
            if (screen[i] is not { } at) continue;
            var color = list.Visible && i == selected ? new Color(1, 0.8f, 0) : Colors.White;
            DrawLine(at, at + new Vector2(0, -40), Colors.Black, 5);
            DrawLine(at, at + new Vector2(0, -40), color, 2);
            DrawRect(new Rect2(at + new Vector2(0, -66), new Vector2(40, 28)), color);
            DrawString(ThemeDB.FallbackFont, at + new Vector2(8, -44), $"{i + 1}", fontSize: 22, modulate: Colors.Black);
        }
    }
}
