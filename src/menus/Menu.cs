using Godot;
using System;
using System.Linq;

public partial class Menu : PanelContainer
{
	static readonly (string name, ushort code)[] Rows =
		{ ("ISO", 0x500F), ("Aperture", 0x5007), ("Shutter", 0xD100), ("Exposure comp.", 0x5010), ("White balance", 0x5005), ("AF mode", 0xD061), ("AF area", Camera.AfArea) };
	Camera cam;
	public Camera Cam { set => cam = value; }
	[Export] public StyleBox Normal, Selected; // row backgrounds
	readonly PanelContainer[] lines = new PanelContainer[10];
	public Action OpenSettings;
	public Action<int> Ghost;
	void OpenGhost() => picker.Open("Ghost image", new(["Off", "From file...", "From camera..."], 0, i => Ghost(i)));
	readonly Label[] values = new Label[7];
	Label modeTitle;
	CheckButton reset;
	readonly ConfigFile config = new();
	int row;
	Vector2 held;
	double wait;
	ValuePicker picker;

	public bool ResetAfterShot => reset.ButtonPressed;

	public override void _Ready()
	{
		string[] ids = { "Iso", "Aperture", "Shutter", "Ev", "WhiteBalance", "AfMode", "AfArea" };
		for (int i = 0; i < ids.Length; i++)
		{
			lines[i] = GetNode<PanelContainer>($"%{ids[i]}Row");
			values[i] = GetNode<Label>($"%{ids[i]}Value");
		}
		lines[7] = GetNode<PanelContainer>("%ResetRow");
		modeTitle = GetNode<Label>("%ModeTitle");
		reset = GetNode<CheckButton>("%Reset");
		config.Load("user://settings.cfg");
		reset.ButtonPressed = config.GetValue("ui", "reset_zoom", true).AsBool();
		reset.Toggled += on =>
		{
			config.SetValue("ui", "reset_zoom", on);
			config.Save("user://settings.cfg");
		};
		lines[8] = new PanelContainer();
		lines[8].AddChild(new Label { Text = "All settings..." });
		lines[7].GetParent().AddChild(lines[8]);
		lines[9] = new PanelContainer();
		lines[9].AddChild(new Label { Text = "Ghost image..." });
		lines[7].GetParent().AddChild(lines[9]);
		picker = ValuePicker.Create(this, GetThemeStylebox("panel"), Normal, Selected);
		for (int i = 0; i < lines.Length; i++)
		{
			int index = i;
			// moving the mouse over a row, or clicking it, opens its values
			lines[i].GuiInput += e =>
			{
				if (e is InputEventMouseMotion && (row != index || !picker.IsOpen)
					|| e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
					{ OpenValues(index); if (index == Rows.Length + 2) OpenGhost(); else if (index == Rows.Length + 1 && e is InputEventMouseButton) OpenSettings(); }
			};
		}
		// the switch covers the last row, so it needs its own
		reset.GuiInput += e => { if (e is InputEventMouseMotion) OpenValues(Rows.Length); };
		Hide(); // left visible in the scene so it can be edited
	}

	public void Toggle()
	{
		picker.Close();
		cam.MenuOpen = Visible = !Visible;
	}

	// A: open the values, or take the highlighted one
	public void Accept()
	{
		if (picker.IsOpen) picker.Confirm();
		else if (row == Rows.Length + 1) OpenSettings();
		else if (row == Rows.Length + 2) OpenGhost();
		else if (row == Rows.Length) reset.ButtonPressed = !reset.ButtonPressed;
		else OpenValues(row);
	}

	// B: true if it only closed the values
	public bool Back()
	{
		if (!picker.IsOpen) return false;
		picker.Close();
		return true;
	}

	void OpenValues(int index)
	{
		row = index;
		if (ValuesOf(index) is { } choices) picker.Open(Rows[index].name, choices);
		else picker.Close();
	}

	// the same controls for the desktop bar
	public static int Count => Rows.Length;
	public static string Title(int i) => i switch { 2 => "Exp. time", 3 => "Exp. comp.", _ => Rows[i].name };
	public string Text(int i) => Show(Code(i));
	public bool Enabled(int i) => cam.Editable(Code(i));

	// up = the larger number, whichever way the camera lists them
	public void ChangeValue(int i, int by)
	{
		if (Rows[i].code == 0xD100 && cam.Props.TryGetValue(Code(i), out var p) && p.Values.Length > 1)
		{
			static double Seconds(uint v) => (double)(v >> 16) / Math.Max(1, v & 0xFFFF);
			if (Seconds(p.Values[0]) > Seconds(p.Values[1])) by = -by;
		}
		(int keep, row) = (row, i);
		Change(by);
		row = keep;
	}

	// auto where there is one, else AF-S and auto area
	public void ResetValue(int i)
	{
		var code = Code(i);
		if (!cam.Editable(code) && Rows[i].code is not (0x5007 or 0xD100)) return;
		uint? plain = Rows[i].code == 0xD061 ? 0u : Rows[i].code == Camera.AfArea ? 0x8011u : null;
		if (plain is { } v)
		{
			if (cam.Props.TryGetValue(code, out var p) && p.Values.Contains(v)) cam.Set(code, v);
			return;
		}
		(int keep, row) = (row, i);
		Auto();
		row = keep;
	}

	// null when the row has nothing to choose from right now
	public Choices ValuesOf(int index)
	{
		if (index >= Rows.Length) return null;
		var code = Code(index);
		if (!cam.Editable(code) || !cam.Props.TryGetValue(code, out var p) || p.Values.Length == 0) return null;
		var names = Array.ConvertAll(p.Values, v => Name(code, v));
		int current = Array.IndexOf(p.Values, p.Current);
		ushort autoIso = code == 0xD1AA ? (ushort)0xD0AD : (ushort)0xD054;
		if (code != 0x500F && code != 0xD1AA) return new(names, current, i => cam.Set(code, p.Values[i]));
		// ISO has an auto entry on top
		bool auto = Value(autoIso) == 1;
		return new(names.Prepend("Auto").ToArray(), auto ? 0 : current + 1, i =>
		{
			if (i == 0) cam.Set(autoIso, 1);
			else
			{
				if (auto) cam.Set(autoIso, 0);
				cam.Set(code, p.Values[i - 1]);
			}
		});
	}

	uint Value(ushort code) => cam.Props.TryGetValue(code, out var p) ? p.Current : 0;

	public void Step(double delta)
	{
		var v = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down", 0.3f);
		var dir = v == Vector2.Zero ? v : Math.Abs(v.X) > Math.Abs(v.Y)
			? new Vector2(Math.Sign(v.X), 0) : new Vector2(0, Math.Sign(v.Y));
		wait -= delta;
		if (dir != Vector2.Zero && (dir != held || wait <= 0))
		{
			// the further the stick is pushed, the shorter the repeat interval
			wait = dir != held ? 0.35 : Mathf.Lerp(0.4f, 0.06f, Math.Min(v.Length(), 1f));
			// up/down goes along the open values, else along the rows;
			// left/right changes the value either way
			if (picker.IsOpen) { if (dir.Y != 0) picker.Move((int)dir.Y); }
			else row = Mathf.PosMod(row + (int)dir.Y, lines.Length);
			if (dir.X != 0) Change((int)dir.X);
		}
		held = dir;
		if (picker.IsOpen)
		{
			if (ValuesOf(row) is { } choices) picker.Sync(choices);
			else picker.Close();
			picker.Beside(GetGlobalRect(), lines[row].GlobalPosition.Y);
		}
		for (int i = 0; i < lines.Length; i++)
			lines[i].AddThemeStyleboxOverride("panel", i == row ? Selected : Normal);
		for (int i = 0; i < Rows.Length; i++) values[i].Text = $"<  {Show(Code(i))}  >";
		modeTitle.Text = $"Mode {InfoOverlay.ModeName(Value(0x500E))}";
		for (int i = 0; i < Rows.Length; i++)
			values[i].Modulate = cam.Editable(Code(i)) ? Colors.White : new Color(0.45f, 0.45f, 0.45f);
	}

	// some bodies report AF mode under 0xD161 rather than 0xD061
	// with the camera in video mode the exposure rows act on the movie settings
	ushort Code(int i) => Rows[i].code switch
	{
		0x500F when cam.VideoMode => 0xD1AA,
		0x5007 when cam.VideoMode => 0xD1A9,
		0xD100 when cam.VideoMode => 0xD1A8,
		0x5010 when cam.VideoMode => 0xD1AB,
		0xD061 when !cam.Props.ContainsKey(0xD061) => 0xD161,
		var code => code
	};

	static ushort Stills(ushort code) => code switch { 0xD1AA => 0x500F, 0xD1A9 => 0x5007, 0xD1A8 => 0xD100, 0xD1AB => 0x5010, _ => code };

	void Change(int by)
	{
		if (row > Rows.Length) return;
		if (row == Rows.Length) { reset.ButtonPressed = by > 0; return; }
		var code = Code(row);
		if (!cam.Editable(code)) return;
		if (!cam.Props.TryGetValue(code, out var p) || p.Values.Length == 0) return;
		if (code == 0x500F && Value(0xD054) == 1) cam.Set(0xD054, 0);
		if (code == 0xD1AA && Value(0xD0AD) == 1) cam.Set(0xD0AD, 0);
		int i = Array.IndexOf(p.Values, p.Current);
		cam.Set(code, p.Values[Math.Clamp(i + by, 0, p.Values.Length - 1)]);
	}

	// Aperture and shutter have no auto value of their own: it comes from the
	// exposure mode (1 M, 2 P, 3 A, 4 S), which the mode dial may lock.
	public void Auto()
	{
		if (row >= Rows.Length) return;
		var code = Rows[row].code;
		uint mode = Value(0x500E);
		if (code == 0x500F) cam.Set(cam.VideoMode ? (ushort)0xD0AD : (ushort)0xD054, 1);
		else if (code == 0x5005) cam.Set(0x5005, 2);
		else if (code == 0x5010) cam.Set(Code(row), 0);
		else if (code == 0x5007 && mode is 1 or 3) cam.Set(0x500E, mode == 1 ? 4u : 2u);
		else if (code == 0xD100 && mode is 1 or 4) cam.Set(0x500E, mode == 1 ? 3u : 2u);
	}

	string Show(ushort code)
	{
		if (!cam.Props.TryGetValue(code, out var p)) return "...";
		uint v = p.Current, mode = Value(0x500E);
		if (code == 0x500F && Value(0xD054) == 1) return $"Auto ({Value(0xD0B5)})";
		if (code == 0xD1AA && Value(0xD0AD) == 1) return "Auto";
		bool auto = code == 0x5007 && mode is 2 or 4 || code == 0xD100 && mode is 2 or 3;
		return Name(code, v) + (auto ? " (auto)" : "");
	}

	// how one value of a setting reads
	static string Name(ushort code, uint v) => Stills(code) switch
	{
		0xD1A6 => v == 1 ? "Video" : "Photo",
		0x500E => InfoOverlay.ModeName(v),
		0xD061 or 0xD161 => v switch { 0 => "AF-S", 1 => "AF-C", 2 => code == 0xD061 ? "AF-F" : "AF-A", 3 or 4 => "MF", _ => $"{v}" },
		Camera.AfArea => v switch
		{
			0x0002 => "Dynamic", 0x8010 => "Single point", 0x8011 => "Auto area", 0x8017 => "Pinpoint",
			0x8018 => "Wide (S)", 0x8019 => "Wide (L)", _ => $"0x{v:X4}"
		},
		0x500F => $"{v}",
		0x5007 => $"f/{v / 100.0}",
		0x5010 => $"{(short)v / 1000.0:+0.0;-0.0;0} EV",
		0xD100 => Shutter(v),
		_ => v switch
		{
			2 => "Auto", 4 => "Sunny", 5 => "Fluorescent", 6 => "Incandescent", 7 => "Flash",
			0x8010 => "Cloudy", 0x8011 => "Shade", 0x8012 => "Kelvin", 0x8013 => "Preset",
			0x8016 => "Natural auto", _ => $"0x{v:X4}"
		}
	};

	public static string Shutter(uint v)
	{
		uint num = v >> 16, den = v & 0xFFFF;
		if (v == 0xFFFFFFFF) return "Bulb";
		if (den == 0 || v >= 0xFFFFFFFD) return "Special";
		if (den == 1) return $"{num}s";
		return num == 1 ? $"1/{den}" : $"{(double)num / den:0.##}s";
	}
}
