using Godot;
using System.Collections.Generic;
using System.IO;

// Focus reliability test: pick the focus points, run, show the table
public partial class Main
{
    bool testing;
    ResultsPage resultsPage;
    ProgressPanel progressPanel;

    const int FocusPoints = 5;
    readonly List<uint> spots = new(); // x, y, zoom area of each chosen focus point
    int testReps;
    bool testFullest;
    Control testScreen;
    SpotMarks spotMarks;

    // numbered flags on the focus points placed so far
    partial class SpotMarks : Control
    {
        public Vector2?[] At = [];

        public override void _Draw()
        {
            var yellow = new Color(1, 0.8f, 0);
            for (int i = 0; i < At.Length; i++)
            {
                if (At[i] is not { } at) continue;
                DrawCircle(at, 6, Colors.Black);
                DrawCircle(at, 4, yellow);
                DrawLine(at, at + new Vector2(0, -40), Colors.Black, 5);
                DrawLine(at, at + new Vector2(0, -40), yellow, 2);
                DrawRect(new Rect2(at + new Vector2(0, -66), new Vector2(40, 28)), yellow);
                DrawString(ThemeDB.FallbackFont, at + new Vector2(12, -44), $"{i + 1}", fontSize: 22, modulate: Colors.Black);
            }
        }
    }

    void PlaceSpots(System.Func<Vector2, Vector2?> project)
    {
        if (spotMarks == null) return;
        var at = new Vector2?[spots.Count / 3];
        for (int i = 0; i < at.Length; i++) at[i] = project(new Vector2(spots[3 * i], spots[3 * i + 1]));
        spotMarks.At = at;
        spotMarks.QueueRedraw();
    }

    // first the user picks the spots to autofocus on, then the test runs by itself
    void StartFocusTest(int reps, bool fullest)
    {
        if (cam.Status != "" || cam.Driving) return;
        side.Toggle();
        if (testScreen == null)
        {
            testScreen = GD.Load<PackedScene>("res://src/focus/calibration/FocusTest.tscn").Instantiate<Control>();
            GetNode("UI").AddChild(testScreen);
            GetNode("UI").MoveChild(testScreen, 1); // below the dialogs
            testScreen.AddChild(spotMarks = new SpotMarks { MouseFilter = Control.MouseFilterEnum.Ignore });
        }
        (testing, testReps, testFullest) = (true, reps, fullest);
        spots.Clear();
        testScreen.Show();
        AskForSpot();

        // only now that the label is in the tree: its script replaces the text when it gets there
        PromptAction("prompt_focus", "af");
        PromptAction("prompt_set", "shoot");
        PromptAction("prompt_exit", "center");
        var label = testScreen.GetNode<RichTextLabel>("%Prompts");
        label.Set("og_text", "[center]{prompt_focus} autofocus    {prompt_set} select point    {prompt_exit} cancel test[/center]");
        label.Set("actions", new Godot.Collections.Array { "prompt_focus", "prompt_set", "prompt_exit" });
        label.Call("_on_switch_controller", 0, 0); // draw now, without waiting for a device change
    }

    void AskForSpot() => testScreen.GetNode<Label>("%Request").Text =
        $"Autofocus on focus point {spots.Count / 3 + 1} of {FocusPoints}   ({spots.Count / 3} placed)";

    void FocusTestInput(string a)
    {
        if (a == "center") dialog.Open("Cancel focus test?", EndFocusTest);
        if (a == "af") // at the square
        {
            SendPoint(point);
            cam.Commands.Enqueue(("af", []));
            if (zoom > 0) SendPoint(look);
        }
        if (a != "shoot" || cam.Status != "" || cam.Driving) return;
        spots.AddRange([(uint)point.X, (uint)point.Y, AreaOf(zoom)]);
        if (spots.Count < 3 * FocusPoints) AskForSpot();
        else RunFocusTest();
    }

    void RunFocusTest()
    {
        testScreen.Hide();
        cam.Progress = null;
        cam.Results = null;
        Run("reliability", [(uint)testReps, testFullest ? 1u : 0u, .. spots]);
        if (progressPanel == null)
        {
            progressPanel = new ProgressPanel { Source = () => cam.Progress, Close = () => cam.CancelStack = true };
            GetNode("UI").AddChild(progressPanel);
            GetNode("UI").MoveChild(progressPanel, dialog.GetIndex());
        }
        progressPanel.Show();
        progressPanel.ShowCloseIcon(binds.Pad["center"]);
    }

    void EndFocusTest()
    {
        testing = false;
        testScreen.Hide();
        side.ShowAutomation();
    }

    void ShowTestResults()
    {
        testing = false;
        progressPanel?.Hide();
        var results = cam.Results;
        if (results == null) { dialog.Notice("The focus test did not finish."); return; }
        if (resultsPage == null)
        {
            resultsPage = new ResultsPage();
            GetNode("UI").AddChild(resultsPage);
            GetNode("UI").MoveChild(resultsPage, dialog.GetIndex()); // over everything but the dialogs
        }
        resultsPage.Save = () => SaveTestResults(results);
        resultsPage.Close = () => { resultsPage.Hide(); side.ShowAutomation(); };
        resultsPage.Fill(results, binds);
    }

    void SaveTestResults(TestResults results)
    {
        if (dialog.Visible) return;
        try
        {
            cam.SaveCalibration(Camera.LensFile(results.Model, results.Lens), results);
            resultsPage.Close();
            cam.Message = "calibration saved";
            var fallback = Camera.DefaultFile(results.Model);
            if (!File.Exists(fallback))
                dialog.Open($"Use these results as the default for {results.Model}?", () =>
                {
                    try { cam.SaveCalibration(fallback, results); }
                    catch (System.Exception e) when (e is IOException or System.UnauthorizedAccessException) { cam.Message = e.Message; }
                });
        }
        catch (System.Exception e) when (e is IOException or System.UnauthorizedAccessException) { dialog.Notice($"Calibration not saved: {e.Message}"); }
    }
}
