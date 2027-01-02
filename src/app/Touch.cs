using Godot;
using System.Collections.Generic;
using System.Linq;

// fingers on the live view: tap focuses, long press only moves the focus point,
// dragging pans and two fingers zoom
public partial class Main
{
	const ulong LongPressMs = 500;
	readonly Dictionary<int, Vector2> fingers = new();
	Vector2 touchStart;
	ulong touchTime;
	bool tap;          // one finger that has neither moved nor been held long
	bool touchClosed;  // this touch closed a menu and does nothing else
	float spread;      // distance between two fingers at the last zoom step

	bool OnPicture(Vector2 at) =>
		!(settings.Visible || devices.Visible || dialog.Visible || gallery.Visible || stacking || testing)
		&& resultsPage is not { Visible: true } && !(BarHeight > 0 && at.Y <= BarHeight)
		&& !new Node[] { menu, side, marks, bottomBar, toolPanel, focusPad }.Any(n => Over(n, at));

	float Spread() => fingers.Values.First().DistanceTo(fingers.Values.Last());

	void Touch(InputEventScreenTouch t)
	{
		if (!t.Pressed)
		{
			if (fingers.Remove(t.Index) && fingers.Count == 0 && tap)
				MoveFocus(t.Position, side.Get("clickFocus", 0) == 0);
			if (fingers.Count == 0) tap = false;
			return;
		}
		// the click made up for this touch arrives first, and may have just closed a menu
		bool closed = touchClosed;
		touchClosed = false;
		if (closed || !OnPicture(t.Position)) return;
		fingers[t.Index] = t.Position;
		tap = fingers.Count == 1;
		(touchStart, touchTime) = (t.Position, Time.GetTicksMsec());
		if (fingers.Count == 2) spread = Spread();
	}

	void TouchDrag(InputEventScreenDrag d)
	{
		if (!fingers.ContainsKey(d.Index)) return;
		fingers[d.Index] = d.Position;
		// a finger is never quite still
		if (tap && d.Position.DistanceTo(touchStart) < 12 / Shrink) return;
		tap = false;
		if (fingers.Count == 2 && spread > 0)
		{
			float now = Spread();
			if (now > spread * 1.3f || now < spread / 1.3f)
			{
				Zoom(now > spread ? 1 : -1);
				spread = now;
			}
		}
		// with two fingers each moves the picture by its share
		if (zoom > 0) Pan(d.Position - d.Relative / fingers.Count, d.Position);
	}

	void CheckLongPress()
	{
		if (!tap || fingers.Count != 1 || Time.GetTicksMsec() - touchTime < LongPressMs) return;
		tap = false;
		MoveFocus(fingers.Values.First(), false);
	}
}
