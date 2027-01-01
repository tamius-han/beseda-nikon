using Godot;
using System;

// Question over everything else: quitting, deleting and clearing use it.
// The warning edition adds an icon and its own text and button names,
// and as a notice it has only OK.
public partial class ConfirmDialog : CenterContainer
{
    [Export] public Color Highlight = new(0.4f, 0.7f, 1), Dim = new(0.5f, 0.5f, 0.5f);
    public Bindings Binds;
    Label text;
    RichTextLabel warningText;
    Control icon;
    Button no, yes;
    VBoxContainer column;
    bool yesSelected, shownForPad, notice;
    ulong shownAt;
    Action confirmed, declined;

    public override void _Ready()
    {
        column = GetNode<VBoxContainer>("Panel/Column");
        text = GetNode<Label>("%Text");
        warningText = GetNode<RichTextLabel>("%WarningText");
        icon = GetNode<Control>("%WarningIcon");
        icon.Draw += DrawWarningIcon;
        no = GetNode<Button>("%No");
        yes = GetNode<Button>("%Yes");
        no.Pressed += Decline;
        yes.Pressed += Confirm;
        Hide();
    }

    // A confirms and B cancels. Enter presses the highlighted button, which starts on cancel
    // onNo: for questions where No does something too
    bool choosing;   // two options rather than yes and no
    ulong chosenAt;

    // two options of which B picks neither
    public void Choose(string question, string first, string second, Action onFirst, Action onSecond)
    {
        text.Text = question;
        Present(false, first, second, onFirst);
        declined = onSecond;
        yes.Icon = no.Icon = null;
        Select(true); // the first option is highlighted
        choosing = true;
        chosenAt = Time.GetTicksMsec();
    }

    public void Open(string question, Action onYes, Action onNo = null)
    {
        choosing = false;
        text.Text = question;
        Present(false, "Yes", "No", onYes);
        declined = onNo;
    }

    // message may use BBCode, such as [b]bold[/b]
    public void Warn(string message, Action onContinue, string confirm = "Continue")
    {
        choosing = false;
        warningText.Text = $"[center]{message}[/center]";
        Present(true, confirm, "Cancel", onContinue);
    }

    // a warning with nothing to decide
    public void Notice(string message)
    {
        Warn(message, null, "OK");
        notice = true;
        no.Hide();
        Select(true);
        shownAt = Time.GetTicksMsec();
    }

    public bool ShowingNotice => Visible && notice;

    // follows the menu text setting
    public void SetTextSize(int size)
    {
        Theme.DefaultFontSize = size;
        warningText.CustomMinimumSize = new Vector2(Math.Min(size * 24, 1180), 0);
        icon.CustomMinimumSize = new Vector2(0, size * 3);
        foreach (var button in new[] { yes, no })
        {
            button.CustomMinimumSize = new Vector2(size * 16 / 3f, size * 2);
            button.AddThemeConstantOverride("icon_max_width", size * 4 / 3);
        }
    }

    void Present(bool warning, string confirm, string cancel, Action onYes)
    {
        notice = false;
        no.Show();
        // half a line of space between the text and the buttons
        var line = text.GetThemeFont("font").GetHeight(text.GetThemeFontSize("font_size"));
        column.AddThemeConstantOverride("separation", Mathf.RoundToInt(line / 2));
        confirmed = onYes;
        declined = null;
        (yes.Text, no.Text) = (confirm, cancel);
        text.Visible = !warning;
        icon.Visible = warningText.Visible = warning;
        Select(false);
        ShowIcons();
        Show();
    }

    void ShowIcons()
    {
        shownForPad = DialogButtons.UsingPad;
        DialogButtons.SetIcon(yes, Binds.Pad["shoot"]);
        DialogButtons.SetIcon(no, Binds.Pad["center"]);
    }

    // switched between controller and keyboard while open
    public override void _Process(double delta)
    {
        if (Visible && shownForPad != DialogButtons.UsingPad) ShowIcons();
    }

    // black exclamation mark on a yellow triangle
    void DrawWarningIcon()
    {
        float w = icon.Size.X / 2, h = icon.Size.Y, u = h / 90; // drawn for a height of 90
        icon.DrawColoredPolygon(new Vector2[] { new(w, 0), new(w + h * 0.57f, h), new(w - h * 0.57f, h) }, new Color(1, 0.8f, 0));
        icon.DrawColoredPolygon(new Vector2[] { new(w - 7 * u, h * 0.3f), new(w + 7 * u, h * 0.3f), new(w + 4 * u, h * 0.67f), new(w - 4 * u, h * 0.67f) }, Colors.Black);
        icon.DrawCircle(new Vector2(w, h * 0.81f), 7 * u, Colors.Black);
    }

    void Confirm()
    {
        Hide();
        confirmed?.Invoke();
    }

    // the No button, or B
    void Decline()
    {
        Hide();
        declined?.Invoke();
    }

    void Select(bool value)
    {
        yesSelected = value;
        DialogButtons.Outline(no, value ? Dim : Highlight);
        DialogButtons.Outline(yes, value ? Highlight : Dim);
    }

    // a is the app's name for the pressed button
    public void Handle(InputEvent e, string a)
    {
        bool enter = e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter };
        if (notice)
        {
            // ignore the rest of the burst that triggered it
            if ((enter || a is "shoot" or "center" or "quit" or "side") && Time.GetTicksMsec() - shownAt > 700) Hide();
            return;
        }
        if (choosing)
        {
            // the press that opened this may be reported again
            if (Time.GetTicksMsec() - chosenAt < 300) return;
            if (a == "center") { Hide(); return; }
            if (a == "shoot") (enter, a) = (true, null); // A takes the highlighted one
        }
        if (e.IsActionPressed("ui_left")) Select(true);
        else if (e.IsActionPressed("ui_right")) Select(false);
        else if (a == "center") Decline();
        else if (a is "quit" or "side") Hide(); // neither answer
        else if (a == "shoot") Confirm();
        else if (enter)
        {
            if (yesSelected) Confirm();
            else Decline();
        }
    }
}
