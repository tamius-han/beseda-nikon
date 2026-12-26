using Godot;

public partial class QuitDialog : CenterContainer
{
    [Export] public Color Highlight = new(0.4f, 0.7f, 1), Dim = new(0.5f, 0.5f, 0.5f);
    Button no, yes;
    bool yesSelected;

    public override void _Ready()
    {
        no = GetNode<Button>("%No");
        yes = GetNode<Button>("%Yes");
        no.Pressed += Hide;
        yes.Pressed += () => GetTree().Quit();
        Hide();
    }

    public void Open()
    {
        Select(false);
        Show();
    }

    void Select(bool value)
    {
        yesSelected = value;
        no.Modulate = value ? Dim : Highlight;
        yes.Modulate = value ? Highlight : Dim;
    }

    // a is the app's name for the pressed button
    public void Handle(InputEvent e, string a)
    {
        if (e.IsActionPressed("ui_left")) Select(false);
        else if (e.IsActionPressed("ui_right")) Select(true);
        else if (a is "center" or "quit") Hide();
        else if (a == "shoot") GetTree().Quit(); // A always exits
        else if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter })
        {
            if (yesSelected) GetTree().Quit();
            else Hide();
        }
    }
}
