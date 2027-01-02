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
	float BottomHeight => bottomBar.Visible ? bottomBar.Size.Y : 0;
	float BarHeight => desktopUi ? menuBar.Size.Y : 0;

	void SetupDisplay()
	{
		GD.Print("UI revision 8"); // tells an old build from a new one
		var ui = GetNode("UI");
		menuBar = new PanelContainer { Theme = side.Theme };
		menuBar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
		menuBar.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.12f, 0.12f, 0.12f) });
		var row = new HBoxContainer();
		menuBar.AddChild(row);
		foreach (var name in new[] { "View", "Gallery", "Settings", "Ghost image" })
		{
			var b = new Button { Text = name, Flat = true, FocusMode = Control.FocusModeEnum.None };
			if (name == "Ghost image") b.Pressed += () => bottomBar.OpenBelow(name,
				new(["Off", "From file...", "From camera..."], 0, i => menu.Ghost(i)), b.GetGlobalRect());
			else b.Pressed += () => { bottomBar.CloseList(); FromBar(name); };
			row.AddChild(b);
		}
		bottomBar = BottomBar.Create(menu, cam, side.Theme);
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
		if (desktopUi && menu.Visible) menu.Toggle(); // the bar takes its place
	}

	void FromBar(string name)
	{
		if (dialog.Visible || stacking || testing || resultsPage is { Visible: true }) return;
		bool wasGallery = gallery.Visible, wasSettings = settings.Visible;
		if (wasGallery) { gallery.Close(); LeftGallery(); }
		if (wasSettings) settings.Hide();
		if (name == "Gallery" && wasGallery || name == "Settings" && wasSettings) return;
		if (name == "View")
		{
			if (marks.Visible) return;
			if (menu.Visible) menu.Toggle();
			side.Toggle();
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
