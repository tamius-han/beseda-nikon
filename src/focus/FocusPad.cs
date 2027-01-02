using Godot;
using System;
using System.Linq;

// manual focus over the live view: a spring-back slider and step buttons.
// On the right of a wide window, along the bottom of a tall one.
public partial class FocusPad : Control
{
	const int Step = 40, Most = 400; // lens steps: one click, and the most sent at once
	static readonly int[] Buttons = { -5, -3, -1, 1, 3, 5 }; // in steps, negative = farther

	Camera cam;
	Func<bool> busy;
	Button[] buttons;
	Rect2 slider;
	bool tall, dragging; // tall = the slider stands upright
	float push;          // -1 far .. +1 near
	float scrolled;      // lens steps asked for and not yet sent, + = nearer
	bool? iconsTall;

	public static FocusPad Create(Camera cam, Func<bool> busy)
	{
		var pad = new FocusPad { cam = cam, busy = busy, Visible = false };
		pad.buttons = Buttons.Select(n =>
		{
			var b = new Button { FocusMode = FocusModeEnum.None, ExpandIcon = true, IconAlignment = HorizontalAlignment.Center,
				TooltipText = $"{(n < 0 ? "Farther" : "Nearer")} {Math.Abs(n)}" };
			b.Pressed += () => pad.Queue(n * Step);
			// round and solid over the picture
			foreach (var (state, shade) in new[] { ("normal", 0.16f), ("hover", 0.28f), ("pressed", 0.42f) })
			{
				var circle = new StyleBoxFlat { BgColor = new Color(shade, shade, shade) };
				circle.SetCornerRadiusAll(1000);
				circle.SetContentMarginAll(6);
				b.AddThemeStyleboxOverride(state, circle);
			}
			pad.AddChild(b);
			return b;
		}).ToArray();
		return pad;
	}

	// area = the live view's part of the window; unit = the menu text size; longest = the slider's limit
	public void Place(Rect2 area, float unit, float longest)
	{
		tall = area.Size.X > area.Size.Y;
		float side = unit * 2.6f, large = unit * 3.4f, gap = unit / 2, thick = side + large + gap * 3; // large = the buttons
		Position = tall ? new Vector2(area.End.X - thick, area.Position.Y) : new Vector2(area.Position.X, area.End.Y - thick);
		Size = tall ? new Vector2(thick, area.Size.Y) : new Vector2(area.Size.X, thick);
		float along = tall ? Size.Y : Size.X, length = Math.Min(along - gap * 2, longest), from = (along - length) / 2;
		// the buttons left of an upright slider, above a lying one
		slider = tall ? new Rect2(large + gap * 2, from, side, length) : new Rect2(from, large + gap * 2, length, side);
		// a quarter of a button between them; smaller buttons if they would not fit
		float round = Math.Min(large, (along - gap * 2) / (buttons.Length * 1.25f - 0.25f));
		float start = (along - round * (buttons.Length * 1.25f - 0.25f)) / 2;
		for (int i = 0; i < buttons.Length; i++)
		{
			float at = start + i * round * 1.25f, beside = gap + (large - round) / 2;
			buttons[i].Position = tall ? new Vector2(beside, at) : new Vector2(at, beside);
			buttons[i].Size = new Vector2(round, round);
			// room between the chevrons and the rim
			foreach (var state in new[] { "normal", "hover", "pressed" })
				((StyleBoxFlat)buttons[i].GetThemeStylebox(state)).SetContentMarginAll(round * 0.18f);
		}
		if (iconsTall != tall)
		{
			iconsTall = tall;
			for (int i = 0; i < buttons.Length; i++) buttons[i].Icon = Chevrons(Math.Abs(Buttons[i]) / 2 + 1, Buttons[i] < 0);
		}
		QueueRedraw();
	}

	// one to three chevrons pointing up or left (farther), else down or right
	Texture2D Chevrons(int count, bool far)
	{
		int turn = tall ? (far ? 0 : 180) : (far ? 270 : 90);
		var paths = string.Concat(Enumerable.Range(0, count).Select(i =>
			$"<path d='M14 {39 + i * 14 - (count - 1) * 7}l18 -14l18 14'/>"));
		var image = new Image();
		image.LoadSvgFromString("<svg xmlns='http://www.w3.org/2000/svg' width='64' height='64'>"
			+ $"<g transform='rotate({turn} 32 32)' fill='none' stroke='white' stroke-width='6'>{paths}</g></svg>", 2);
		return ImageTexture.CreateFromImage(image);
	}

	void Queue(float steps) => scrolled = Math.Clamp(scrolled + steps, -Most, Most);

	public override void _GuiInput(InputEvent e)
	{
		if (e is InputEventMouseButton m)
		{
			// precision wheels send many small notches, each with its share in Factor
			float notch = Step * (m.Factor > 0 ? m.Factor : 1);
			if (m.ButtonIndex == MouseButton.Left)
			{
				dragging = m.Pressed && slider.HasPoint(m.Position);
				Drag(m.Position);
			}
			else if (m.Pressed && m.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelLeft) Queue(-notch);
			else if (m.Pressed && m.ButtonIndex is MouseButton.WheelDown or MouseButton.WheelRight) Queue(notch);
		}
		else if (e is InputEventMouseMotion motion && dragging) Drag(motion.Position);
		else if (e is InputEventPanGesture pan) // touchpads
			Queue(Step * (Math.Abs(pan.Delta.Y) > Math.Abs(pan.Delta.X) ? pan.Delta.Y : pan.Delta.X));
		AcceptEvent();
	}

	void Drag(Vector2 at)
	{
		var from = at - slider.GetCenter();
		push = !dragging ? 0 : Math.Clamp((tall ? from.Y / slider.Size.Y : from.X / slider.Size.X) * 2, -1, 1);
		QueueRedraw();
	}

	public override void _Process(double delta)
	{
		if (!Visible) { dragging = false; push = scrolled = 0; return; }
		// one move at a time: what arrives meanwhile is added up and sent together
		if (busy() || cam.Status != "" || cam.Driving || !cam.Commands.IsEmpty) return;
		float steps = scrolled;
		if (Math.Abs(push) > 0.08f) steps = Math.Sign(push) * (5 + 395 * Mathf.Pow(Math.Abs(push), 3));
		else if (Math.Abs(steps) < 1) return;
		scrolled = 0;
		cam.Driving = true;
		cam.Commands.Enqueue(("mf", [steps > 0 ? 1u : 2u, (uint)Math.Abs(steps)]));
	}

	public override void _Draw()
	{
		DrawRect(new Rect2(Vector2.Zero, Size), new Color(0, 0, 0, 0.45f));
		var centre = slider.GetCenter();
		var half = (tall ? new Vector2(0, slider.Size.Y) : new Vector2(slider.Size.X, 0)) / 2;
		DrawLine(centre - half, centre + half, new Color(1, 1, 1, 0.5f), 4);
		var across = tall ? new Vector2(slider.Size.X / 3, 0) : new Vector2(0, slider.Size.Y / 3);
		DrawLine(centre - across, centre + across, Colors.White, 2);
		DrawCircle(centre + half * push, Math.Min(slider.Size.X, slider.Size.Y) * 0.4f, new Color(1, 0.8f, 0));
	}
}
