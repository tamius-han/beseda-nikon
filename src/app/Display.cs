using Godot;
using System;

// full screen or window, desktop sizes and the menu bar
public partial class Main
{
	// how much smaller everything is drawn in desktop mode: 26 px menu text becomes 16
	const float DesktopScale = 16f / 26;
	public static float Shrink { get; private set; } = 1;
	float systemScale = 1;

	PanelContainer menuBar;
	bool desktopUi;
	bool? fullScreen;

	BottomBar bottomBar;
	PanelContainer toolPanel;
	FocusPad focusPad;           // manual focus controls, in focus automation
	Control[] positionTools;     // side buttons only for focus positions
	Control captureTool;
	bool sideByMouse;   // the menu was opened from the top bar
	ulong mouseLeftAt;  // 0 while the mouse is on the menu
	const ulong LeaveMs = 250;

	// menus opened with the mouse close shortly after it leaves them
	void CloseWhenLeft()
	{
		if (!side.Visible) sideByMouse = false;
		bool menuOpen = desktopUi && sideByMouse, list = desktopUi && bottomBar.ListOpen;
		var at = GetViewport().GetMousePosition();
		// the bar a menu hangs from counts as part of it; Over() includes submenus and value lists
		bool away = (menuOpen || list) && !(menuOpen && (at.Y <= BarHeight || Over(side, at))) && !(list && Over(bottomBar, at));
		if (!away) { mouseLeftAt = 0; return; }
		if (mouseLeftAt == 0) mouseLeftAt = Time.GetTicksMsec();
		else if (Time.GetTicksMsec() - mouseLeftAt >= LeaveMs)
		{
			if (menuOpen && side.Visible) side.Toggle();
			bottomBar.CloseList();
			mouseLeftAt = 0;
		}
	}
	float SideWidth => toolPanel.Visible ? toolPanel.Size.X : 0;
	float BottomHeight => bottomBar.Visible ? bottomBar.Size.Y : 0;
	float BarHeight => desktopUi ? menuBar.Size.Y : 0;

	void SetupDisplay()
	{
		GD.Print("UI revision 17"); // tells an old build from a new one
		var ui = GetNode("UI");
		menuBar = new PanelContainer { Theme = side.Theme };
		menuBar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
		menuBar.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.12f, 0.12f, 0.12f) });
		var row = new HBoxContainer();
		menuBar.AddChild(row);
		foreach (var name in new[] { "View", "Overlays", "Multiple exposure", "Focus automation", "Gallery", "Settings" })
		{
			var b = new Button { Text = name, Flat = true, FocusMode = Control.FocusModeEnum.None };
			b.Pressed += () => { bottomBar.CloseList(); FromBar(name, b.Position.X); };
			// the menus also open when pointed at
			if (name is not ("Gallery" or "Settings"))
				b.MouseEntered += () => { if (!gallery.Visible && !settings.Visible) { bottomBar.CloseList(); FromBar(name, b.Position.X); } };
			row.AddChild(b);
		}
		side.Desktop = () => desktopUi;
		side.Ghost = i => menu.Ghost(i);
		bottomBar = BottomBar.Create(menu, cam, side, side.Theme);
		// Focus and shoot: a column left of the picture, between the two bars
		toolPanel = new PanelContainer { Theme = side.Theme };
		toolPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.LeftWide);
		toolPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.12f, 0.12f, 0.12f) });
		var tools = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
		toolPanel.AddChild(tools);
		Button Tool(string name, string icon, System.Action act)
		{
			// laid out by hand: the text keeps its size and the icon gets all the room left
			var button = new Button { FocusMode = Control.FocusModeEnum.None };
			var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
			column.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
			column.AddChild(new TextureRect { Texture = GD.Load<Texture2D>($"res://img/material/{icon}.svg"),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				SizeFlagsVertical = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
			column.AddChild(new Label { Text = name, HorizontalAlignment = HorizontalAlignment.Center });
			button.AddChild(column);
			button.Pressed += () => { bottomBar.CloseList(); act(); };
			tools.AddChild(button);
			return button;
		}
		Tool("Focus", "center_focus_strong", TryAutofocus);
		var manual = Tool("Manual focus", "tune_large", () => focusPad.Visible = !focusPad.Visible);
		var capture = Tool("Capture", "add_a_photo", () => { if (!stacking && !testing) TakeShot(); });
		var add = Tool("Add", "add_large", SavePosition);
		var spacer = new Control();
		tools.AddChild(spacer);
		var sort = Tool("Sort", "sort_large", () => { if (marks.Marks.Count >= 2) OrderByDistance(true); }); // far first
		positionTools = [manual, add, spacer, sort];
		captureTool = capture;
		focusPad = FocusPad.Create(cam, () => dialog.Visible || stacking || testing);
		ui.AddChild(focusPad);
		ui.MoveChild(focusPad, 1);
		ui.AddChild(toolPanel);
		ui.MoveChild(toolPanel, 1);
		marks.AddAsked = SavePosition;
		ui.AddChild(bottomBar);
		ui.MoveChild(bottomBar, dialog.GetIndex());
		ui.AddChild(menuBar); // over the settings screen, so it can be closed from here
		ApplyDisplay();
		ApplySettings(); // text sizes depend on the mode
	}

	// settings: fullscreen 0 yes, 1 no, 2 auto; desktop 0 no, 1 yes, 2 auto
	void ApplyDisplay()
	{
		bool mobile = OS.HasFeature("mobile");
		int f = side.Get("fullscreen", 2), d = side.Get("desktop", 2);
		bool full = f == 0 || f == 2 && (mobile || !ScreenInfo.Large);
		desktopUi = d == 1 || d == 2 && !mobile && ScreenInfo.Large;

		var window = GetWindow();
		// only when the choice changes, so that a resized window is left alone
		if (full != fullScreen)
		{
			fullScreen = full;
			window.Mode = full ? Window.ModeEnum.Fullscreen : Window.ModeEnum.Windowed;
			if (!full)
			{
				var area = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
				var size = (Vector2I)((Vector2)area.Size * 0.8f);
				window.Size = size;
				window.Position = area.Position + (area.Size - size) / 2;
			}
		}

		// desktop: fixed size in pixels (times the system's scaling) instead of growing with the window
		systemScale = ScreenInfo.Scale(window.CurrentScreen);
		Shrink = desktopUi ? DesktopScale : 1;
		window.ContentScaleMode = desktopUi ? Window.ContentScaleModeEnum.Disabled : Window.ContentScaleModeEnum.CanvasItems;
		UpdateScale();
	}

	void UpdateScale()
	{
		float factor = desktopUi ? systemScale * DesktopScale : 1;
		var window = GetWindow();
		if (!Mathf.IsEqualApprox(window.ContentScaleFactor, factor)) window.ContentScaleFactor = factor;
	}

	void UpdateBar()
	{
		// the window may have moved to a screen with another scale
		if (desktopUi && !OperatingSystem.IsLinux()) systemScale = ScreenInfo.Scale(GetWindow().CurrentScreen);
		UpdateScale();
		menuBar.Visible = desktopUi && !devices.Visible;
		settings.OffsetTop = menuBar.Visible ? menuBar.Size.Y : 0;
		bool controls = menuBar.Visible && !settings.Visible && !gallery.Visible && !testing;
		if (!controls) bottomBar.CloseList();
		bottomBar.Visible = controls;
		toolPanel.Visible = controls;
		foreach (var tool in positionTools) tool.Visible = marks.Visible;
		captureTool.Visible = !marks.Visible;
		if (!controls || !marks.Visible) focusPad.Visible = false;
		if (focusPad.Visible)
		{
			var corner = new Vector2(SideWidth, BarHeight);
			focusPad.Place(new Rect2(corner, GetViewportRect().Size - corner - new Vector2(0, BottomHeight)),
				side.Theme.DefaultFontSize, 720 / Shrink);
		}
		toolPanel.OffsetTop = BarHeight;
		toolPanel.OffsetBottom = -BottomHeight;
		(marks.Desktop, marks.Inset) = (desktopUi, SideWidth);
		StyleScreens();
		CloseWhenLeft();
		CheckLongPress();
		if (desktopUi && menu.Visible) menu.Toggle(); // the bar takes its place
	}

	void FromBar(string name, float x)
	{
		if (dialog.Visible || stacking || testing || resultsPage is { Visible: true }) return;
		bool wasGallery = gallery.Visible, wasSettings = settings.Visible;
		if (wasGallery) { gallery.Close(); LeftGallery(); }
		if (wasSettings) settings.Hide();
		if (name == "Gallery" && wasGallery || name == "Settings" && wasSettings) return;
		if (name is not ("Gallery" or "Settings"))
		{
			if (marks.Visible) return;
			if (menu.Visible) menu.Toggle();
			var root = name == "View" ? "Menu" : name;
			if (side.Root != root) side.OpenRoot(root, x);
			sideByMouse = true;
		}
		else if (name == "Gallery") OpenGallery();
		else
		{
			if (menu.Visible) menu.Toggle();
			if (side.Visible) side.Toggle();
			settings.Open();
		}
	}
}
