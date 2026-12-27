using Godot;

// Lens backlash calibration mode: focus on something close, then on something far.
// The focus reliability test uses the same screen to pick its point.
public partial class Main
{
    const int Testing = 3;
    int calibrating; // 0 = off, 1 = close point, 2 = far point, Testing
    (Vector2 Point, uint Area) chosen, close; // the spot being measured, and the first one
    int closeDistance;
    Control calibration;
    Label request;

    void StartCalibration(int step)
    {
        if (cam.Status != "" || cam.Driving) return;
        side.Toggle();
        if (calibration == null) BuildCalibration();
        calibrating = step;
        calibration.Show();
        ShowCalibrationPrompts();
        ShowRequest();
    }

    void BuildCalibration()
    {
        calibration = GD.Load<PackedScene>("res://src/Calibration.tscn").Instantiate<Control>();
        request = calibration.GetNode<Label>("%Request");
        GetNode("UI").AddChild(calibration);
        GetNode("UI").MoveChild(calibration, 1); // below the dialogs
    }

    // only after the label is in the tree: its script replaces the text when it gets there
    void ShowCalibrationPrompts()
    {
        PromptAction("prompt_focus", "af");
        PromptAction("prompt_set", "shoot");
        PromptAction("prompt_exit", "center");
        var label = calibration.GetNode<RichTextLabel>("%Prompts");
        var what = calibrating == Testing ? "test" : "calibration";
        calibration.GetNode<Label>("%Title").Text = calibrating == Testing ? "FOCUS RELIABILITY TEST" : "LENS BACKLASH CALIBRATION";
        label.Set("og_text", $"[center]{{prompt_focus}} focus    {{prompt_set}} confirm focus    {{prompt_exit}} cancel {what}[/center]");
        label.Set("actions", new Godot.Collections.Array { "prompt_focus", "prompt_set", "prompt_exit" });
        label.Call("_on_switch_controller", 0, 0); // draw now, without waiting for a device change
    }

    void ShowRequest() => request.Text = calibrating == Testing ? "Focus at the point to test"
        : calibrating == 1
        ? "Focus at something close to the camera"
        : "Focus at something far from the camera";

    void CalibrationInput(string a)
    {
        if (a == "center") dialog.Open(calibrating == Testing ? "Cancel focus test?" : "Cancel backlash calibration?", EndCalibration);
        if (a == "af") // at the square
        {
            SendPoint(point);
            cam.Commands.Enqueue(("af", []));
            if (zoom > 0) SendPoint(look);
        }
        if (a != "shoot" || cam.Status != "" || cam.Driving) return;
        chosen = (point, AreaOf(zoom));
        cam.CalDistance = cam.CalBacklash = -1;
        cam.Report = null;
        if (calibrating == Testing) Run("reliability", []);
        else if (calibrating == 1) Run("cal_close", []);
        else Run("cal_far",
        [
            (uint)close.Point.X, (uint)close.Point.Y, close.Area, (uint)closeDistance,
            (uint)chosen.Point.X, (uint)chosen.Point.Y, chosen.Area
        ]);
    }

    // the camera is done; after a failure the same step is simply asked again
    void CalibrationMeasured()
    {
        if (calibrating == Testing)
        {
            EndCalibration();
            dialog.Notice(cam.Report ?? "The focus test did not finish.");
        }
        else if (calibrating == 1 && cam.CalDistance >= 0)
        {
            (close, closeDistance) = (chosen, cam.CalDistance);
            calibrating = 2;
            ShowRequest();
        }
        else if (calibrating == 2 && cam.CalBacklash >= 0)
        {
            side.Store("backlash", cam.CalBacklash);
            cam.Message = $"lens backlash: {cam.CalBacklash} steps";
            EndCalibration();
        }
    }

    void EndCalibration()
    {
        calibrating = 0;
        calibration.Hide();
        side.ShowAutomation();
    }
}
