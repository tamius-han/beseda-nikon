using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Manual calibration: the user sets the pause after each move for every speed, and the
// same tests then say how the lens does with them
public partial class Camera
{
    public static readonly string[] ManualTests =
        ["Range near to far", "Range far to near", "Short walk from near", "Short walk from far",
            "Medium walk from near", "Medium walk from far", "Long walk from near", "Long walk from far"];
    public static readonly int[] WalkPoints = [3, 5, 10]; // short, medium, long
    const int ManualReps = 5;

    // pauses: ms for each of Speeds, fastest first
    void ManualCalibration(uint[] pauses)
    {
        trace = new() { "phase,steps,response,milliseconds,busy_polls,false_end,pause" };
        var results = testResults = new TestResults { Model = Model, Lens = LensName, Kind = "manual" };
        (testFullest, quick) = (false, false);
        Results = null;
        Progress = null;
        countOffsets.Clear();
        (testStarted, moveCount, pausedMs) = (System.Environment.TickCount64, 0, 0);
        try
        {
            pauseAfterMove = SettlePause;
            LensPosition = -1;
            Progress = new TestProgress(new Grade[1], 0, 0, "Measuring the lens range", [], [], 0, 1, 1,
                testStarted, testStarted, 0) { Columns = [] };
            var previous = Previous();
            MeasureRange(previous);

            // a short lens range cannot take the top speed, as in the automatic tests
            int fastest = Math.Min(Speeds[0], FocusRange / MinMoves / MeasureStep * MeasureStep);
            results.Steps = fastest > Speeds[1] ? [fastest, .. Speeds[1..]] : Speeds[1..];
            foreach (int step in results.Steps)
            {
                var speed = new SpeedResults
                {
                    Step = step, Pause = (int)pauses[step > Speeds[1] ? 0 : Array.IndexOf(Speeds, step)],
                    // not tested here: kept from the last automatic calibration
                    Backlash = previous.FirstOrDefault(s => s.Step == step)?.Backlash ?? 0,
                };
                foreach (var name in ManualTests) speed.Rows.Add(new TestRow { Name = name });
                results.Speeds.Add(speed);
            }
            for (int s = 0; s < results.Speeds.Count; s++) TestManualSpeed(s);
            LensPosition = -1;
        }
        catch (InvalidDataException e) { results.Stopped = e.Message; }
        finally
        {
            SaveLog(results);
            trace = null;
            calibrationFor = null; // back to the saved pause and backlash
            pauseAfterMove = SettlePause;
            Results = results;
            Stacking = false;
        }
    }

    // With the fastest speed a previous automatic calibration found reliable: count the
    // fast moves that fit, go out again one short of that, and count the rest slowly
    void MeasureRange(SpeedCal[] previous)
    {
        var fast = previous.Where(s => s.Step > MeasureStep && s.Shortest(Grade.Pass) != null).MaxBy(s => s.Step);
        if (fast != null)
        {
            testStep = fast.Step;
            ToLimit(-1);
            pauseAfterMove = fast.Shortest(Grade.Pass).Value;
            int fit = 0;
            phase = "range, fast moves";
            while (fit * fast.Step <= 80_000) { Step(); if (!Drive(fast.Step)) break; fit++; }
            pauseAfterMove = SettlePause;
            if (fit >= 2)
            {
                ToLimit(-1);
                pauseAfterMove = fast.Shortest(Grade.Pass).Value;
                Move(1, (fit - 1) * fast.Step, "range, out again");
                int rest = Count(1, "range, rest", true);
                pauseAfterMove = SettlePause;
                FocusRange = LensPosition = (fit - 1) * fast.Step + rest;
                return;
            }
        }
        pauseAfterMove = SettlePause;
        CountRange();
    }

    void TestManualSpeed(int s)
    {
        var speed = testResults.Speeds[s];
        testStep = speed.Step;
        int pause = speed.Pause.Value, moves = FocusRange / speed.Step;
        // WalkMs collects into the last of Speeds, so time the walks here for this one
        var timing = new SpeedResults();
        if (moves < MinMoves)
        {
            foreach (var row in speed.Rows) row.Grades[0] = Grade.Skipped;
            return;
        }

        // a test the lens breaks off counts as failed
        void Attempt(int[] tests, Func<int[]> run)
        {
            int[] off = null;
            try { off = run(); }
            catch (InvalidDataException) when (!CancelStack) { }
            for (int i = 0; i < tests.Length; i++) Judge(speed.Rows[tests[i]], 0, off?[i] ?? -1);
        }

        Attempt([0, 1], () =>
        {
            int most = (moves - 1) * speed.Step; // stops short of the other end, the rest is counted
            List<int> up = new(), down = new();
            void Cross(string name)
            {
                Move(1, most, name + " near to far");
                up.Add(Count(1, name + " near to far, rest", true));
                Move(-1, most, name + " far to near");
                down.Add(Count(-1, name + " far to near, rest", true));
            }
            pauseAfterMove = SettlePause;
            ToLimit(-1);
            Cross("reference"); // slowly, so that the fast ones have something to agree with
            pauseAfterMove = pause;
            for (int r = 1; r <= ManualReps; r++)
            {
                PublishManual(s, [0, 1], "Lens range", r);
                Cross($"{r}");
            }
            return [Spread(up), Spread(down)];
        });

        string[] lengths = ["Short", "Medium", "Long"];
        for (int w = 0; w < WalkPoints.Length; w++)
            foreach (int end in new[] { -1, 1 })
            {
                int test = 2 + 2 * w + (end < 0 ? 0 : 1);
                Attempt([test], () =>
                {
                    int worst = 0;
                    for (int r = 1; r <= ManualReps; r++)
                    {
                        PublishManual(s, [test], $"{lengths[w]} random walk", r);
                        var last = testResults.Speeds[^1];
                        long ms = last.WalkMs, count = last.WalkMoves;
                        worst = Math.Max(worst, Walk(end, moves, pause, $"{r} {ManualTests[test]}", WalkPoints[w]));
                        timing.WalkMs += last.WalkMs - ms;
                        timing.WalkMoves += last.WalkMoves - count;
                        (last.WalkMs, last.WalkMoves) = (ms, count);
                    }
                    return [worst];
                });
                speed.WalkMs = timing.WalkMs;
                speed.WalkMoves = timing.WalkMoves;
            }
    }

    // the results as a table: a row per test, a column per speed
    public static TestRow[] ManualRows(TestResults results) => ManualTests.Select((name, t) =>
    {
        var row = new TestRow { Name = name, Grades = new Grade[results.Steps.Length], Spreads = new int[results.Steps.Length] };
        for (int s = 0; s < results.Speeds.Count; s++)
            (row.Grades[s], row.Spreads[s]) = (results.Speeds[s].Rows[t].Grades[0], results.Speeds[s].Rows[t].Spreads[0]);
        return row;
    }).ToArray();

    public static string[] ManualColumns(TestResults results) =>
        results.Speeds.Select(s => $"{s.Step} steps, {s.Pause} ms").ToArray();

    void PublishManual(int speed, int[] tests, string name, int run)
    {
        int per = ManualTests.Length, count = testResults.Speeds.Count;
        var rows = ManualRows(testResults);
        var segments = new Grade[per * count];
        for (int s = 0; s < count; s++)
            for (int t = 0; t < per; t++) segments[s * per + t] = rows[t].Grades[s];
        int done = segments.Count(g => g != Grade.Blank);
        long now = System.Environment.TickCount64;
        long left = done == 0 ? 600_000 : (now - testStarted) * (segments.Length - done) / done;
        Progress = new TestProgress(segments, speed * per + tests[0], (run - 1f) / ManualReps,
            $"Speed {testStep}: {name}", rows, tests, speed, run, ManualReps, testStarted, now, left)
            { Columns = ManualColumns(testResults) };
    }
}
