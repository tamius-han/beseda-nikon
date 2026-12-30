using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Smallest step test: which moves below the slowest calibrated speed does the lens
// really carry out? A count can only be made in moves of 40, so a single small move
// cannot be checked: instead a long way is made of them, and the lens has to arrive.
public partial class Camera
{
    public static readonly int[] StepSizes = [20, 10, 5, 4, 3, 2, 1]; // tried in this order
    const int StepWay = 480; // lens steps, a whole number of every size

    static string StepsName => "steps.cfg";

    void StepTest()
    {
        trace = new() { "phase,steps,response,milliseconds,busy_polls,false_end,pause" };
        var results = testResults = new TestResults { Model = Model, Lens = LensName, Kind = "steps" };
        (testFullest, quick) = (false, false);
        Results = null;
        Progress = null;
        countOffsets.Clear();
        (testStarted, moveCount, pausedMs) = (System.Environment.TickCount64, 0, 0);
        string[] columns = Array.ConvertAll(StepSizes, s => $"{s}");
        var rows = new[] { "From near", "From far" }
            .Select(name => new TestRow { Name = name, Grades = new Grade[StepSizes.Length], Spreads = new int[StepSizes.Length] })
            .ToArray();
        try
        {
            // the pause calibration found good for the slowest speed
            var slow = Calibration.FirstOrDefault(s => s.Step == MeasureStep);
            int pause = slow?.Shortest(Grade.Pass) ?? slow?.Shortest(Grade.Warn) ?? SettlePause;
            pauseAfterMove = SettlePause;
            LensPosition = -1;
            Progress = new TestProgress(new Grade[1], 0, 0, "Measuring the lens range", [], [], 0, 1, 1,
                testStarted, testStarted, 0) { Columns = [] };
            testStep = MeasureStep;
            MeasureRange(Previous());
            int way = Math.Min(StepWay, (FocusRange - 2 * MeasureStep) / 120 * 120);
            if (way < 120) throw new InvalidDataException("lens range too short for this test");

            // moves each size needs, for the time estimate
            int all = StepSizes.Sum(s => way / s), made = 0;
            long began = System.Environment.TickCount64;
            for (int s = 0; s < StepSizes.Length; s++)
            {
                int size = StepSizes[s];
                var speed = new SpeedResults { Step = size, Pause = pause };
                for (int e = 0; e < 2; e++)
                {
                    int end = e == 0 ? -1 : 1, off;
                    long now = System.Environment.TickCount64;
                    Progress = new TestProgress(rows.SelectMany(r => r.Grades).ToArray(), e * StepSizes.Length + s, 0,
                        $"Moves of {size} steps, {rows[e].Name.ToLower()}", rows, [e], s, 1, 1, testStarted, now,
                        made == 0 ? (long)all * 2 * (pause + 90) : (now - began) * (2 * all - made) / made) { Columns = columns };
                    try
                    {
                        int offset = CountOffset(end);
                        testStep = size;
                        pauseAfterMove = SettlePause;
                        ToLimit(end);
                        Move(-end, MeasureStep / 2, $"step {size}");
                        pauseAfterMove = pause;
                        long ms = System.Environment.TickCount64, paused = pausedMs, moves = moveCount;
                        Move(-end, way, $"step {size}", size);
                        speed.WalkMs += System.Environment.TickCount64 - ms - (pausedMs - paused);
                        speed.WalkMoves += moveCount - moves;
                        off = Off(Count(end, $"step {size} back", true) - offset - way, $"step {size}");
                    }
                    // a lens that refuses so small a move has failed it
                    catch (InvalidDataException) when (!CancelStack) { off = -1; }
                    Judge(rows[e], s, off);
                    made += way / size;
                }
                // one count either way is already a miss here: the distance has to be exact
                if (rows.Any(r => r.Grades[s] != Grade.Pass)) break;
                results.Speeds.Add(speed);
            }
            LensPosition = -1;
        }
        catch (InvalidDataException e) { results.Stopped = e.Message; }
        finally
        {
            SaveLog(results);
            trace = null;
            calibrationFor = null;
            pauseAfterMove = SettlePause;
            Results = results;
            Stacking = false;
        }
    }

    // the sizes that passed, kept beside the profiles: they hold whichever profile is in use
    public void SaveSteps(TestResults results)
    {
        var folder = LensFolder(results.Model, results.Lens);
        Directory.CreateDirectory(folder);
        var config = new ConfigFile();
        foreach (var speed in results.Speeds)
        {
            var section = Section(speed.Step);
            config.SetValue(section, "walk", "P");
            config.SetValue(section, "tested", new[] { speed.Pause.Value });
            config.SetValue(section, "move_ms", speed.MoveMs);
        }
        var error = config.Save($"{folder}/{StepsName}");
        if (error != Error.Ok) throw new IOException($"could not save: {error}");
        Commands.Enqueue(("reload_calibration", []));
    }

    // the profile's speeds, plus the small moves tested on this lens (or shipped for it)
    SpeedCal[] WithSteps(SpeedCal[] profile)
    {
        var slow = profile.FirstOrDefault(s => s.Step == MeasureStep);
        if (slow == null) return profile;
        var file = LensFolders(UserRoot, Model, LensName).Concat(LensFolders(BuiltIn, Model, LensName))
            .Select(folder => $"{folder}/{StepsName}").FirstOrDefault(Godot.FileAccess.FileExists);
        var config = new ConfigFile();
        if (file == null || config.Load(file) != Error.Ok) return profile;
        return [.. profile, .. Read(config).Where(s => s.Step < MeasureStep).Select(s => s with { Backlash = slow.Backlash })];
    }
}
