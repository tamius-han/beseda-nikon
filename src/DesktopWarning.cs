using Godot;

public partial class DesktopWarning : CenterContainer
{
    ulong shownAt;
    bool done;

    public override void _Ready()
    {
        GetNode<Button>("%Ok").Pressed += Hide;
        Hide();
    }

    public void Warn()
    {
        if (done) return; // once per run
        done = true;
        shownAt = Time.GetTicksMsec();
        Show();
    }

    // ignore the rest of the burst that triggered the warning
    public void Dismiss()
    {
        if (Time.GetTicksMsec() - shownAt > 700) Hide();
    }
}
