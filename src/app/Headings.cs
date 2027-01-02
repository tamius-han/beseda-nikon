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
		// the side buttons: square, the icon over the text, sized from the text
		foreach (var button in toolPanel.GetChild(0).GetChildren().OfType<Button>())
		{
			button.CustomMinimumSize = new Vector2(body * 5, body * 5);
			// above and below the icon: a quarter of its size; under the text: a quarter of the text size
			var column = button.GetChild<VBoxContainer>(0);
			float text = column.GetChild<Label>(1).GetCombinedMinimumSize().Y, under = body / 4f;
			float icon = (body * 5 - text - under) / 1.5f; // icon + 2 paddings + text = the square
			column.OffsetLeft = column.OffsetRight = 0;
			column.OffsetTop = icon / 4;
			column.OffsetBottom = -under;
			column.AddThemeConstantOverride("separation", Mathf.RoundToInt(icon / 4));
		}
		var geo = GD.Load<Font>("res://fonts/Geo/Geo-Regular.ttf");
		void Heading(Label label)
		{
			label.AddThemeFontOverride("font", geo);
			label.AddThemeFontSizeOverride("font_size", desktopUi ? body * 2 : 34);
		}
		// two buttons' worth of room above Sort
		positionTools[2].CustomMinimumSize = new Vector2(0, body * 10);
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
