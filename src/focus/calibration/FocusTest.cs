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
        $"Autofocus on focus point {spots.Count / 3 + 1} of {FocusPoints}";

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
            progressPanel = new ProgressPanel { Source = () => cam.Progress };
            GetNode("UI").AddChild(progressPanel);
            GetNode("UI").MoveChild(progressPanel, dialog.GetIndex());
        }
        progressPanel.Show();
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
        if (results.Pause is not int pause || dialog.Visible) return;
        try
        {
            cam.SaveCalibration(Camera.LensFile(results.Model, results.Lens), pause, results.Backlash);
            resultsPage.Close();
            cam.Message = "calibration saved";
            var fallback = Camera.DefaultFile(results.Model);
            if (!File.Exists(fallback))
                dialog.Open($"Use these results as the default for {results.Model}?", () =>
                {
                    try { cam.SaveCalibration(fallback, pause, results.Backlash); }
                    catch (System.Exception e) when (e is IOException or System.UnauthorizedAccessException) { cam.Message = e.Message; }
                });
        }
        catch (System.Exception e) when (e is IOException or System.UnauthorizedAccessException) { dialog.Notice($"Calibration not saved: {e.Message}"); }
    }
}
