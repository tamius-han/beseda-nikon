using Godot;
using System.Linq;

// the position, calibration and results screens: heading font and sizes, no pad hints with a mouse
public partial class Main
{
	(int, bool, float, Control, Control) styled;

	void StyleScreens()
	{
		var now = (side.Theme.DefaultFontSize, desktopUi, BarHeight, testScreen, (Control)resultsPage);
		if (desktopUi && Input.MouseMode != Input.MouseModeEnum.Visible)
			Input.MouseMode = Input.MouseModeEnum.Visible; // the pad prompts hide the cursor
		foreach (var screen in new[] { marks, testScreen })
			if (screen?.GetNodeOrNull<Control>("%Prompts") is { } hints) hints.Modulate = desktopUi ? Colors.Transparent : Colors.White;
		if (now == styled) return;
		styled = now;

		int body = side.Theme.DefaultFontSize;
		// the side buttons: square, a large icon over the text, both following the text size
		foreach (var button in toolPanel.GetChild(0).GetChildren().OfType<Button>())
		{
			button.AddThemeConstantOverride("icon_max_width", body * 5 / 2);
			button.AddThemeConstantOverride("h_separation", body / 4);
			button.CustomMinimumSize = new Vector2(body * 5, body * 5);
		}
		var geo = GD.Load<Font>("res://fonts/Geo/Geo-Regular.ttf");
		void Heading(Label label)
		{
			label.AddThemeFontOverride("font", geo);
			label.AddThemeFontSizeOverride("font_size", desktopUi ? body * 2 : 34);
		}
		foreach (var screen in new[] { marks, testScreen })
		{
			if (screen?.GetNodeOrNull<Label>("Title") is not { } title) continue;
			Heading(title);
			// under the menu bar
			title.OffsetTop = 24 + BarHeight;
			title.OffsetBottom = title.OffsetTop + title.GetCombinedMinimumSize().Y;
			if (screen.GetNodeOrNull<Label>("Request") is { } request)
			{
				if (desktopUi) request.AddThemeFontSizeOverride("font_size", body);
				request.Position = new Vector2(request.Position.X, title.OffsetBottom + 8);
			}
		}
		if (resultsPage == null) return;
		resultsPage.OffsetTop = BarHeight;
		var labels = resultsPage.FindChildren("*", "Label", true, false).Cast<Label>().ToArray();
		if (labels.Length == 0) return;
		Heading(labels[0]);
		if (desktopUi)
			foreach (var label in labels.Skip(1).Take(2)) label.AddThemeFontSizeOverride("font_size", body);
	}
}
