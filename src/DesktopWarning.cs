using Godot;

public partial class DesktopWarning : CenterContainer
{
	ulong shownAt;
	bool done;

	Button ok;
	public Bindings Binds;

	public override void _Ready()
	{
		ok = GetNode<Button>("%Ok");
		DialogButtons.Outline(ok, Colors.White);
		ok.Pressed += Hide;
		Hide();
	}

	public void Warn()
	{
		if (done) return; // once per run
		done = true;
		shownAt = Time.GetTicksMsec();
		DialogButtons.SetIcon(ok, Binds.Pad["shoot"]);
		Show();
	}

	// ignore the rest of the burst that triggered the warning
	public void Dismiss()
	{
		if (Time.GetTicksMsec() - shownAt > 700) Hide();
	}
}
