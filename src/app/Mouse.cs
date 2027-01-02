using Godot;
using System;
using System.Linq;

// mouse and touch on the live view, and Escape (touches arrive as left clicks)
public partial class Main
{
	Vector2 shownMiddle, shownCrop; // what Layout() last put on screen
	bool dragging;                  // a middle button drag that began on the picture
	ulong wheelAt;

	public override void _Input(InputEvent e)
	{
		if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
		{
			// in desktop mode Escape never asks about quitting
			if (!settings.Visible && (CloseAll() || desktopUi)) GetViewport().SetInputAsHandled();
		}
		else if (e is InputEventMouseMotion motion) Drag(motion);
		else if (e is InputEventMouseButton button)
		{
			if (button.ButtonIndex == MouseButton.Middle && !button.Pressed) dragging = false;
			else if (button.Pressed && Click(button)) GetViewport().SetInputAsHandled();
		}
	}

	// closes whatever is open on top of the live view; false if there was nothing
	bool CloseAll()
	{
		if (bottomBar.ListOpen) { bottomBar.CloseList(); return true; }
		bool any = false;
		if (dialog.Visible) { dialog.Hide(); return true; }
		if (devices.Visible)
		{
			if (devices.Selected == null) return false; // the launch screen stays
			devices.Close();
			return true;
		}
		if (resultsPage is { Visible: true }) { resultsPage.Hide(); return true; }
		if (gallery.Visible) { gallery.Close(); LeftGallery(); return true; }
		if (stacking) { cam.CancelStack = true; return true; }
		if (menu.Visible) { menu.Toggle(); any = true; }
		if (side.Visible) { side.Toggle(); any = true; }
		if (marks.Visible) { marks.Hide(); any = true; }
		return any;
	}

	// is the position on a panel or button of this menu, its value lists included
	static bool Over(Node node, Vector2 at)
	{
		if (node is Control { Visible: false }) return false;
		if (node is PanelContainer or BaseButton && ((Control)node).GetGlobalRect().HasPoint(at)) return true;
		return node.GetChildren().Any(child => Over(child, at));
	}

	// true when the click is used up
	bool Click(InputEventMouseButton m)
	{
		if (settings.Visible || devices.Visible || dialog.Visible || resultsPage is { Visible: true }) return false;
		if (BarHeight > 0 && m.Position.Y <= BarHeight) return false;
		var button = m.ButtonIndex;
		if (toolPanel.Visible && Over(toolPanel, m.Position) && !side.Visible) return false;
		if (bottomBar.Visible)
		{
			if (Over(bottomBar, m.Position))
			{
				if (side.Visible && button is MouseButton.Left or MouseButton.Right) side.Toggle();
				return false;
			}
			if (bottomBar.ListOpen && button is MouseButton.Left or MouseButton.Right) { bottomBar.CloseList(); return true; }
		}
		if (gallery.Visible)
		{
			if (button == MouseButton.WheelUp) gallery.Flip(-1);
			else if (button == MouseButton.WheelDown) gallery.Flip(1);
			else if (button == MouseButton.Right) gallery.Back();
			else if (button == MouseButton.Left && m.DoubleClick) gallery.Accept();
			else return false;
			if (!gallery.Visible) LeftGallery();
			return true;
		}
		bool click = button is MouseButton.Left or MouseButton.Right;
		if (menu.Visible || side.Visible)
		{
			if (!click || Over(menu, m.Position) || Over(side, m.Position)) return false;
			if (menu.Visible) menu.Toggle();
			if (side.Visible) side.Toggle();
			return true; // closing is all this click does
		}
		if (marks.Visible)
		{
			if (Over(marks, m.Position)) return false;
			if (click && (marks.InOptions || marks.InPull))
			{
				for (int i = 0; i < 3 && (marks.InOptions || marks.InPull); i++) marks.Back();
				return true;
			}
		}
		if (stacking || testing) return false;

		if (button is MouseButton.WheelUp or MouseButton.WheelDown)
		{
			if (!m.CtrlPressed) return false;
			// touchpads send a stream of these
			if (Time.GetTicksMsec() - wheelAt > 80) Zoom(button == MouseButton.WheelUp ? 1 : -1);
			wheelAt = Time.GetTicksMsec();
			return true;
		}
		if (button == MouseButton.Middle) { dragging = zoom > 0; return dragging; }
		if (!click || !havePoint || view.Texture == null || shownCrop.X <= 0) return false;

		// through the picture's own transform, so rotation and mirroring are covered
		var offset = view.ToLocal(m.Position) / shownCrop;
		if (Math.Abs(offset.X) > 0.5f || Math.Abs(offset.Y) > 0.5f) return false;
		point = (shownMiddle + offset * Area()).Clamp(Vector2.Zero, whole - Vector2.One);
		look = ClampView(look);
		panned = false;
		if (button == MouseButton.Left && side.Get("clickFocus", 0) == 0) TryAutofocus();
		return true;
	}

	void Drag(InputEventMouseMotion m)
	{
		if (!dragging || zoom == 0 || shownCrop.X <= 0 || (m.ButtonMask & MouseButtonMask.Middle) == 0) return;
		var moved = (view.ToLocal(m.Position) - view.ToLocal(m.Position - m.Relative)) / shownCrop * Area();
		look = ClampView(look - moved); // the picture follows the mouse, the focus point stays
		panned = true;
		GetViewport().SetInputAsHandled();
	}
}
