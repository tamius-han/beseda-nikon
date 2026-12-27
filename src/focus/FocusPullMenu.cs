using Godot;
using System;
using System.Globalization;

// Y in "set positions": how the lens travels to the selected position and how long it stays
public partial class FocusMarks
{
    const int TransitRow = 0, HoldRow = 1, EaseRow = 2;
    static readonly string[] EaseNames = { "Linear", "Ease in", "Ease out", "Ease in-out" };

    public Func<SpeedCal[]> Calibration;
    PanelContainer pull;
    Label pullTitle, pullNote;
    VBoxContainer pullRows;
    int pullRow, before; // before = value when editing began, for B
    ValuePicker picker;  // the transitions
    PanelContainer easeLine;
    bool editing;        // up/down changes the value too
    string typed;        // digits typed so far
    int adjusting;
    double delay, pending;

    public bool InPull => pull.Visible;

    // the two accuracy symbols, drawn so that they do not depend on the font
    partial class Symbols : Control
    {
        public Grade At30, At60;

        public override void _Draw()
        {
            float s = Size.Y / 20f;
            void One(Grade grade, float x)
            {
                if (grade == Grade.Blank)
                {
                    DrawString(ThemeDB.FallbackFont, new Vector2(x + 4 * s, 16 * s), "?", fontSize: (int)(18 * s), modulate: Colors.Gray);
                    return;
                }
                var color = ResultsPage.ColorOf(grade);
                void Line(float x1, float y1, float x2, float y2) =>
                    DrawLine(new Vector2(x + x1 * s, y1 * s), new Vector2(x + x2 * s, y2 * s), color, 4 * s, true);
                if (grade == Grade.Pass) { Line(2, 10, 7, 15); Line(6, 15, 16, 3); }
                else if (grade == Grade.Warn) { Line(9, 2, 9, 11); Line(9, 14, 9, 18); }
                else { Line(3, 3, 15, 15); Line(15, 3, 3, 15); }
            }
            One(At30, 0);
            One(At60, 22 * s);
        }
    }

    void BuildPull()
    {
        pull = new PanelContainer { Visible = false, SizeFlagsVertical = SizeFlags.ShrinkBegin };
        var column = new VBoxContainer();
        pull.AddChild(column);
        column.AddChild(pullTitle = new Label());
        column.AddChild(pullRows = new VBoxContainer());
        column.AddChild(pullNote = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart });
        GetNode("Panels").AddChild(pull);
    }

    // false when there is no position to set up
    public bool TogglePull()
    {
        if (InPull) { ClosePull(); return true; }
        if (selected >= Marks.Count) return false;
        options.Hide();
        open = Submenu.None;
        picker.Close();
        pull.Show();
        pullRow = IsFirst ? HoldRow : TransitRow;
        Refresh();
        return true;
    }

    void ClosePull()
    {
        picker.Close();
        EndEdit();
        pull.Hide();
        Refresh();
    }

    bool IsFirst => View()[0] == selected;
    bool OnTime => pullRow != EaseRow;
    int Value => pullRow == TransitRow ? Marks[selected].TransitMs : Marks[selected].HoldMs;

    void SetTime(int ms) => Marks[selected] = pullRow == TransitRow
        ? Marks[selected] with { TransitMs = Math.Clamp(ms, 100, 600_000) }
        : Marks[selected] with { HoldMs = Math.Clamp(ms, 0, 600_000) };

    void ChangeEase(int by) => SetEase(Mathf.PosMod((int)Marks[selected].Ease + by, EaseNames.Length));
    void SetEase(int ease) => Marks[selected] = Marks[selected] with { Ease = (Ease)ease };

    Choices Eases() => new(EaseNames, (int)Marks[selected].Ease, i => { SetEase(i); Refresh(); });

    void OpenEases()
    {
        EndEdit();
        pullRow = EaseRow;
        picker.Open("Transition", Eases());
        Refresh();
    }

    void HoverPull(int row)
    {
        if (!InPull || editing) return;
        if (row == EaseRow) { if (!picker.IsOpen) OpenEases(); }
        else if (picker.IsOpen) { picker.Close(); pullRow = row; Refresh(); }
    }

    void BeginEdit()
    {
        if (editing) return;
        editing = true;
        before = Value;
    }

    void Commit()
    {
        if (typed != null && double.TryParse(typed, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s))
            SetTime((int)Math.Round(Math.Min(s, 600) * 1000));
        typed = null;
    }

    void EndEdit()
    {
        Commit();
        editing = false;
    }

    // A
    void ActivatePull()
    {
        if (picker.IsOpen) picker.Confirm();
        else if (!OnTime) OpenEases();
        else if (editing) EndEdit();
        else BeginEdit();
        Refresh();
    }

    // B
    void BackPull()
    {
        if (picker.IsOpen) { picker.Close(); return; }
        if (!editing) { ClosePull(); return; }
        typed = null;
        SetTime(before);
        editing = false;
        Refresh();
    }

    // typing into a time field; true if the key was used
    public bool Type(InputEventKey e)
    {
        if (!InPull || !e.Pressed || !OnTime) return false;
        if (picker.IsOpen) return false;
        var key = e.Keycode;
        int digit = key >= Key.Key0 && key <= Key.Key9 ? (int)(key - Key.Key0)
            : key >= Key.Kp0 && key <= Key.Kp9 ? (int)(key - Key.Kp0) : -1;
        if (digit >= 0)
        {
            BeginEdit();
            if ((typed?.Length ?? 0) < 6) typed += digit;
        }
        else if (key is Key.Period or Key.Comma or Key.KpPeriod)
        {
            BeginEdit();
            if (typed?.Contains('.') != true) typed = (typed ?? "0") + ".";
        }
        else if (key == Key.Backspace)
        {
            BeginEdit();
            typed ??= Seconds(Value);
            if (typed.Length > 0) typed = typed[..^1];
        }
        else if (key is Key.Enter or Key.KpEnter) { if (!e.Echo) ActivatePull(); }
        else if (key == Key.Escape && editing) BackPull();
        else return false;
        Refresh();
        return true;
    }

    static string Seconds(int ms) => (ms / 1000.0).ToString("0.0#", CultureInfo.InvariantCulture);

    // left stick: how fast a time changes, by how far it is pushed (ms per second)
    static double Rate(float push) => push < 0.45f ? 500 : push < 0.7f ? 1000 : push < 0.95f ? 5000 : 10000;

    void PullStep(double delta)
    {
        bool Down(Key key, JoyButton button)
        {
            if (Input.IsKeyPressed(key)) return true;
            foreach (int d in Input.GetConnectedJoypads())
                if (Input.IsJoyButtonPressed(d, button)) return true;
            return false;
        }
        var stick = Vector2.Zero;
        foreach (int d in Input.GetConnectedJoypads())
        {
            var v = new Vector2(Input.GetJoyAxis(d, JoyAxis.LeftX), Input.GetJoyAxis(d, JoyAxis.LeftY));
            if (v.Length() > stick.Length()) stick = v;
        }
        if (stick.Length() < 0.25f) stick = Vector2.Zero;
        int dy = (Down(Key.Down, JoyButton.DpadDown) ? 1 : 0) - (Down(Key.Up, JoyButton.DpadUp) ? 1 : 0);
        int right = Down(Key.Right, JoyButton.DpadRight) ? 1 : 0;
        bool dpadLeft = false; // "back", as in the other menus
        foreach (int d in Input.GetConnectedJoypads()) dpadLeft |= Input.IsJoyButtonPressed(d, JoyButton.DpadLeft);
        int dx = right - (Input.IsKeyPressed(Key.Left) ? 1 : 0);
        if (dpadLeft) { if (held != 9) BackPull(); held = 9; return; }

        bool vertical = Math.Abs(stick.Y) > Math.Abs(stick.X);
        // change of a time: left/right always, up/down once A has opened the field
        float turn = 0;
        if (stick != Vector2.Zero && (!vertical || editing)) turn = vertical ? -stick.Y : stick.X;
        else if (dx != 0) turn = 0.6f * dx;
        else if (dy != 0 && editing) turn = -0.6f * dy;

        if (OnTime && turn != 0)
        {
            held = 0;
            int dir = Math.Sign(turn);
            Commit();
            if (dir != adjusting) // a tap changes the value exactly once
            {
                (adjusting, delay, pending) = (dir, 0.3, 0);
                SetTime(Value + dir * 100);
                Refresh();
            }
            else if ((delay -= delta) <= 0)
            {
                pending += Rate(Math.Min(Math.Abs(turn), 1)) * delta;
                int by = (int)(pending / 100) * 100;
                if (by == 0) return;
                pending -= by;
                SetTime(Value + dir * by);
                Refresh();
            }
            return;
        }
        adjusting = 0;

        // rows, and the choice of transition
        int y = stick != Vector2.Zero && vertical && !editing ? Math.Sign(stick.Y) : editing ? 0 : dy;
        int x = stick != Vector2.Zero && !vertical ? Math.Sign(stick.X) : dx;
        if (OnTime) x = 0;
        int move = y * 3 + x;
        wait -= delta;
        if (move == 0) { held = 0; return; }
        if (held == 9 || (move == held && wait > 0)) return;
        wait = move != held ? 0.35 : 0.2;
        held = move;
        if (y != 0 && picker.IsOpen) picker.Move(y);
        else if (y != 0)
        {
            EndEdit();
            int top = IsFirst ? HoldRow : TransitRow;
            pullRow = top + Mathf.PosMod(pullRow - top + y, EaseRow - top + 1);
        }
        else ChangeEase(x);
        if (picker.IsOpen) picker.Sync(Eases());
        Refresh();
    }

    // lens steps travelled to get here, null if not known
    int? Travel()
    {
        var view = View();
        int at = view.IndexOf(selected);
        if (at <= 0) return null;
        int a = Marks[view[at - 1]].Distance, b = Marks[selected].Distance;
        return a < 0 || b < 0 ? null : Math.Abs(b - a);
    }

    void RefreshPull()
    {
        Empty(pullRows);
        if (!InPull) { picker.Close(); return; }
        if (selected >= Marks.Count) { pull.Hide(); return; }
        var mark = Marks[selected];
        bool first = IsFirst;
        if (first && pullRow == TransitRow) pullRow = HoldRow;
        pullTitle.Text = $"Focus pull: {mark.Letter}";

        string Field(int row, int ms) => typed != null && pullRow == row ? $"{typed}_"
            : editing && pullRow == row ? $"[ {Seconds(ms)} s ]" : $"{Seconds(ms)} s";

        var transit = Row(pullRows, "Transit time", first ? "-" : Field(TransitRow, mark.TransitMs),
            pullRow == TransitRow, first ? null : () => ClickPull(TransitRow), () => HoverPull(TransitRow));
        string note = "";
        if (first)
        {
            ((Control)transit.GetParent()).Modulate = new Color(1, 1, 1, 0.4f);
            note = "First position: the lens goes straight here.";
        }
        else
        {
            var grades = (At30: Grade.Blank, At60: Grade.Blank);
            var speeds = Calibration?.Invoke() ?? [];
            if (Travel() is not int distance) note = "Sort positions to check the speed.";
            else
            {
                grades = FocusPull.Check(distance, mark.TransitMs, mark.Ease, speeds);
                note = speeds.Length == 0 ? "No walk test data: run the focus reliability test and save it."
                    : "Symbols: 30 fps, 60 fps.";
            }
            int size = Side.Theme.DefaultFontSize;
            transit.AddChild(new Symbols { At30 = grades.At30, At60 = grades.At60,
                CustomMinimumSize = new Vector2(size * 1.7f, size * 0.8f), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        }
        if (!Manual) note += " Playing is only available in manual focus mode.";
        Row(pullRows, "Hold time", Field(HoldRow, mark.HoldMs), pullRow == HoldRow, () => ClickPull(HoldRow), () => HoverPull(HoldRow));
        easeLine = (PanelContainer)Row(pullRows, "Transition", $"<  {EaseNames[(int)mark.Ease]}  >", pullRow == EaseRow,
            () => OpenEases(), () => HoverPull(EaseRow)).GetParent();
        pullNote.Text = note;
    }

    // after layout, so that the rows are where they will be drawn
    void PlacePicker()
    {
        if (picker.IsOpen) picker.Beside(pull.GetGlobalRect(), easeLine.GlobalPosition.Y);
    }

    void ClickPull(int row)
    {
        picker.Close();
        if (row != pullRow) EndEdit();
        pullRow = row;
        ActivatePull();
    }
}
