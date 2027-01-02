using Godot;
using System;
using System.Collections.Generic;

// desktop mode: the camera's controls along the bottom, the exposure meter in the middle
public partial class BottomBar : PanelContainer
{
	Menu menu;
	Camera cam;
	Control area, meter;
	HBoxContainer cells;
	ValuePicker picker;
	readonly List<(PanelContainer Cell, Label Title, Label Value)> shown = new();
	int open = -1;  // camera row whose list is open; -1 none or another list
	Rect2 anchor;   // what the open list belongs to
	bool above;
	ulong wheelAt;

	public bool ListOpen => picker.IsOpen;

	public static BottomBar Create(Menu menu, Camera cam, Theme theme)
	{
		var bar = new BottomBar { menu = menu, cam = cam, Theme = theme };
		bar.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
		bar.GrowVertical = GrowDirection.Begin;
		var back = new StyleBoxFlat { BgColor = new Color(0.12f, 0.12f, 0.12f) };
		back.SetContentMarginAll(4);
		bar.AddThemeStyleboxOverride("panel", back);
		bar.AddChild(bar.area = new Control { MouseFilter = MouseFilterEnum.Ignore });
		bar.area.AddChild(bar.cells = new HBoxContainer());
		bar.area.AddChild(bar.meter = new Control { MouseFilter = MouseFilterEnum.Ignore });
		bar.meter.Draw += bar.DrawMeter;
		var chosen = new StyleBoxFlat { BgColor = new Color(0.2f, 0.4f, 0.8f) };
		bar.picker = ValuePicker.Create(bar, back, new StyleBoxFlat { BgColor = Colors.Transparent }, chosen);
		for (int i = 0; i < Menu.Count; i++) bar.AddCell(i);
		return bar;
	}

	void AddCell(int row)
	{
		if (row > 0)
		{
			// two units wide: a hairline disappears when the interface is scaled down
			var line = new VSeparator();
			line.AddThemeStyleboxOverride("separator", new StyleBoxLine { Color = new Color(0.4f, 0.4f, 0.4f), Thickness = 2, Vertical = true });
			cells.AddChild(line);
		}
		var cell = new PanelContainer { MouseDefaultCursorShape = CursorShape.PointingHand };
		cell.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
		var column = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
		column.AddThemeConstantOverride("separation", 0);
		var title = new Label { HorizontalAlignment = HorizontalAlignment.Center, Modulate = new Color(0.65f, 0.65f, 0.65f) };
		var value = new Label { HorizontalAlignment = HorizontalAlignment.Center };
		column.AddChild(title);
		column.AddChild(value);
		cell.AddChild(column);
		cells.AddChild(cell);
		shown.Add((cell, title, value));
		cell.GuiInput += e =>
		{
			if (e is not InputEventMouseButton { Pressed: true } m) return;
			if (m.ButtonIndex == MouseButton.Left)
			{
				bool again = open == row && picker.IsOpen;
				CloseList();
				if (!again && menu.ValuesOf(row) is { } choices) { Open(Menu.Title(row), choices, cell.GetGlobalRect(), true); open = row; }
			}
			else if (m.ButtonIndex == MouseButton.Right) { CloseList(); menu.ResetValue(row); }
			else if (m.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown && Time.GetTicksMsec() - wheelAt > 60)
			{
				CloseList();
				wheelAt = Time.GetTicksMsec();
				menu.ChangeValue(row, m.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
			}
			cell.AcceptEvent();
		};
	}

	void Open(string name, Choices choices, Rect2 from, bool over)
	{
		(anchor, above) = (from, over);
		picker.Theme = Theme;
		picker.Open(name, choices);
	}

	// a list for a button elsewhere, under it
	public void OpenBelow(string name, Choices choices, Rect2 from)
	{
		CloseList();
		Open(name, choices, from, false);
	}

	public void CloseList()
	{
		open = -1;
		picker.Close();
	}

	public override void _Process(double delta)
	{
		// the list below the top bar is a child, so the bar must be there to show it
		if (!Visible) return;
		int size = Theme.DefaultFontSize;
		for (int i = 0; i < shown.Count; i++)
		{
			var (cell, title, value) = shown[i];
			// small capitals are faked: capitals at three quarters of the size
			title.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(size * 0.75f));
			title.Text = Menu.Title(i).ToUpperInvariant();
			value.Text = menu.Text(i);
			value.Modulate = menu.Enabled(i) ? Colors.White : new Color(0.45f, 0.45f, 0.45f);
			cell.CustomMinimumSize = new Vector2(size * 5, 0);
		}
		cells.Size = cells.GetCombinedMinimumSize();
		area.CustomMinimumSize = new Vector2(0, cells.Size.Y);
		// in the middle, or right of the controls if they reach that far
		meter.Position = new Vector2(Math.Max(area.Size.X / 2, cells.Size.X + size * 8), 0);
		meter.QueueRedraw();

		if (!picker.IsOpen) return;
		if (open >= 0)
		{
			if (menu.ValuesOf(open) is { } choices) picker.Sync(choices);
			else { CloseList(); return; }
		}
		picker.Place(anchor, above);
	}

	// -3 .. +3 stops in thirds around x = 0
	void DrawMeter()
	{
		int size = Theme.DefaultFontSize;
		float stop = size * 2, y = area.Size.Y * 0.55f;
		var font = meter.GetThemeDefaultFont();
		for (int i = -9; i <= 9; i++)
		{
			float x = i * stop / 3;
			meter.DrawLine(new Vector2(x, y), new Vector2(x, y - size * (i == 0 ? 0.8f : i % 3 == 0 ? 0.6f : 0.3f)), Colors.White, 1);
		}
		// light meter; as in the info overlay, positive is taken as over
		float ev = cam.Props.TryGetValue(0xD1B1, out var p) ? (sbyte)p.Current / 6f : 0;
		float at = Math.Clamp(ev, -3, 3) * stop;
		meter.DrawRect(new Rect2(Math.Min(0, at), y + 3, Math.Abs(at), 4), new Color(1, 0.8f, 0));
		meter.DrawRect(new Rect2(at - 1.5f, y + 1, 3, 8), new Color(1, 0.8f, 0));
		int small = Mathf.RoundToInt(size * 0.75f);
		meter.DrawString(font, new Vector2(-3 * stop - size, y), "−", fontSize: size);
		meter.DrawString(font, new Vector2(3 * stop + size * 0.5f, y), "+", fontSize: size);
		meter.DrawString(font, new Vector2(-size, y + small + 8), $"{ev:+0.0;-0.0;0.0}", HorizontalAlignment.Center, size * 2, small);
	}
}
