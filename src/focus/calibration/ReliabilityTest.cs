using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

public enum Grade { Blank, Pass, Warn, Fail, Skipped }

public class TestRow
{
    public string Name;
    public Grade[] Grades = new Grade[Camera.Pauses.Length];
    public int[] Spreads = new int[Camera.Pauses.Length]; // in moves, -1 = the test broke off
}

public class TestResults
{
    public string Model, Lens, Stopped = "", Log = "";
    public List<TestRow> Rows = new();
    public int Backlash;  // lens steps
    public int? Pause;    // shortest pause every timing test passed with, -1 = no pause
    public int? FocusPause; // pause the focus test ran with
}

// what the progress screen shows; a new one is published before every run
// Running: the rows being tested now, at the pause in Column
public record TestProgress(Grade[] Segments, int Current, float Fraction, string Name,
    TestRow[] Rows, int[] Running, int Column, int Run, int Reps, long Started, long At, long Left)
{
    public int Percent
    {
        get
        {
            int done = 0;
            foreach (var g in Segments) if (g != Grade.Blank) done++;
            return (int)((done + Fraction) * 100 / Segments.Length);
        }
    }
}

// Focus reliability test: the same moves counted several times with shorter and shorter
// pauses between them. No backlash compensation here, this shows what the lens really does.
public partial class Camera
{
    // ms after each move; 0 still calls Sleep, -1 does not
    public static readonly int[] Pauses = [200, 150, 100, 50, 30, 20, 15, 10, 5, 2, 1, 0, -1];

    public volatile TestResults Results;
    public volatile TestProgress Progress;
    public static readonly string[] TestNames =
        ["Backlash at far", "Backlash at near", "Walk from near", "Walk from far", "Range near to far", "Range far to near", FocusRow];
    public const string FocusRow = "Focus test";
    const int Walks = 6, Points = 5;
    List<TestRow> testRows;
    bool testFullest;
    Grade[] segments; // backlash at far and near, every pause for the walks and the range, the focus points
    int focusPause = 50;
    long testStarted, moveCount, pausedMs;
    int lensMoves, testReps; // lensMoves: the focus range in moves, for the estimate
    List<string> trace; // one line per lens move while testing, else null
    string phase = "";

    static int WalkUnit => 2;
    static int RangeUnit => 2 + Pauses.Length;
    static int FocusUnit => 2 + 2 * Pauses.Length;
    static string Label(int pause) => pause < 0 ? "no pause" : $"{pause} ms pause";

    // spots: x, y, zoom area of every focus point the user picked
    void ReliabilityTest(int reps, bool fullest, uint[] spots)
    {
        trace = new() { "phase,steps,response,milliseconds,busy_polls,false_end,pause" };
        var results = new TestResults { Model = Model, Lens = LensName };
        (testRows, testFullest) = (results.Rows, fullest);
        foreach (var name in TestNames) results.Rows.Add(new TestRow { Name = name });
        TestRow backFar = testRows[0], backNear = testRows[1], focus = testRows[6];
        TestRow[] walks = [testRows[2], testRows[3]], ranges = [testRows[4], testRows[5]];
        var timing = walks.Concat(ranges).ToArray();
        List<int> deviations = new();
        Results = null;
        segments = new Grade[FocusUnit + Points];
        (testStarted, moveCount, pausedMs, testReps, lensMoves, focusPause) = (System.Environment.TickCount64, 0, 0, reps, 0, 50);
        Progress = null;
        try
        {
            pauseAfterMove = SettlePause;
            LensPosition = -1;
            CountRange();
            int moves = lensMoves = FocusRange / MeasureStep;
            if (moves < 8) throw new InvalidDataException("focus range too short to test");

            // backlash: from a limit, a random way towards the other one, and count back
            foreach (var (row, limit) in new[] { (backFar, 1), (backNear, -1) })
            {
                List<int> found = new();
                for (int r = 1; r <= reps; r++)
                {
                    Publish(limit > 0 ? 0 : 1, row.Name, r);
                    ToLimit(limit);
                    int away = Random.Shared.Next(3, Math.Max(4, moves - 3)) * MeasureStep;
                    Move(-limit, away, $"{r} {row.Name} away");
                    found.Add(Count(limit, $"{r} {row.Name} back") - away);
                }
                Judge(row, 0, Spread(found));
                segments[limit > 0 ? 0 : 1] = row.Grades[0];
                deviations.AddRange(found);
            }

            // each test goes through all its pauses before the next one starts
            for (int i = 0; i < Pauses.Length; i++)
            {
                int pause = Pauses[i];
                Level(i, fullest, walks, WalkUnit + i, () =>
                {
                    int[] worst = [0, 0];
                    for (int r = 1; r <= reps; r++)
                    {
                        Publish(WalkUnit + i, $"Random walk, {Label(pause)}", r);
                        // from the near end, then from the far end
                        for (int w = 0; w < 2; w++)
                            worst[w] = Math.Max(worst[w], Walk(w == 0 ? -1 : 1, moves, pause, $"{r} {walks[w].Name}"));
                    }
                    return worst;
                });
            }
            for (int i = 0; i < Pauses.Length; i++)
            {
                int pause = Pauses[i];
                Level(i, fullest, ranges, RangeUnit + i, () =>
                {
                    pauseAfterMove = SettlePause;
                    ToLimit(-1);
                    pauseAfterMove = pause;
                    List<int> up = new(), down = new();
                    for (int r = 1; r <= reps; r++)
                    {
                        Publish(RangeUnit + i, $"Range, {Label(pause)}", r);
                        up.Add(Count(1, $"{r} near to far"));
                        down.Add(Count(-1, $"{r} far to near"));
                    }
                    return [Spread(up), Spread(down)];
                });
            }
            FocusTestPoints(results, focus, timing, spots, moves, reps);
            LensPosition = -1;
        }
        catch (InvalidDataException e) { results.Stopped = e.Message; }
        finally
        {
            // a backlash that does not repeat is not worth saving
            if (deviations.Count > 0 && backFar.Grades[0] != Grade.Fail && backNear.Grades[0] != Grade.Fail)
                results.Backlash = Math.Max(0, deviations.Order().ElementAt(deviations.Count / 2));
            for (int i = 0; i < Pauses.Length; i++)
                if (timing.All(row => row.Grades[i] == Grade.Pass)) results.Pause = Pauses[i];
            SaveLog(results);
            trace = null;
            calibrationFor = null; // back to the saved pause and backlash
            pauseAfterMove = SettlePause;
            Results = results;
            Stacking = false;
        }
    }

    // From one end: random moves inside the range, then count back to that end.
    // Returns how far off the count is, in moves.
    int Walk(int end, int moves, int pause, string name)
    {
        pauseAfterMove = SettlePause;
        ToLimit(end);
        pauseAfterMove = pause;
        // half a move more, so that the count back does not end on a rounding edge
        Move(-end, MeasureStep / 2, name);
        int at = 0; // whole moves away from the end
        for (int i = 0; i < Walks; i++)
        {
            int to;
            do to = Random.Shared.Next(1, moves - 1); while (to == at);
            Move(to > at ? -end : end, Math.Abs(to - at) * MeasureStep, name);
            at = to;
        }
        return Math.Abs(Count(end, name + " back") / MeasureStep - at);
    }

    // How well autofocus finds the same spot again: focus each chosen point over and over,
    // counting to the closer end stop. Run with the second shortest pause no timing test
    // failed; changes no calibration.
    void FocusTestPoints(TestResults results, TestRow row, TestRow[] timing, uint[] spots, int moves, int reps)
    {
        var usable = Enumerable.Range(0, Pauses.Length)
            .Where(i => timing.All(t => t.Grades[i] is Grade.Pass or Grade.Warn)).ToArray();
        if (usable.Length == 0)
        {
            for (int p = 0; p < Points; p++) row.Grades[p] = segments[FocusUnit + p] = Grade.Skipped;
            return;
        }
        int pause = Pauses[usable[^Math.Min(2, usable.Length)]];
        results.FocusPause = focusPause = pause;
        for (int p = 0; p < Points; p++)
        {
            uint x = spots[3 * p], y = spots[3 * p + 1], area = spots[3 * p + 2];
            try
            {
                Publish(FocusUnit + p, $"Focus point {p + 1}, {Label(pause)}", 1);
                // which end stop is closer to this point
                pauseAfterMove = SettlePause;
                FocusOn(x, y, area);
                pauseAfterMove = pause;
                int end = Count(-1, $"find focus point {p + 1}") / MeasureStep <= moves / 2 ? -1 : 1;
                pauseAfterMove = SettlePause;
                ToLimit(end);
                List<int> found = new();
                for (int r = 1; r <= reps; r++)
                {
                    Publish(FocusUnit + p, $"Focus point {p + 1}, {Label(pause)}", r);
                    pauseAfterMove = pause;
                    FocusOn(x, y, area); // every time starting at that end stop
                    found.Add(Count(end, $"{r} focus point {p + 1}"));
                }
                Judge(row, p, Spread(found));
            }
            catch (InvalidDataException) when (!CancelStack) { Judge(row, p, -1); }
            segments[FocusUnit + p] = row.Grades[p];
        }
    }

    // one group of tests at one pause; a test that failed is not tried with shorter ones.
    // run returns how far off each row is, in moves
    void Level(int i, bool fullest, TestRow[] rows, int unit, Func<int[]> run)
    {
        bool Dead(TestRow row) => !fullest && row.Grades.Take(i).Any(g => g is Grade.Fail or Grade.Skipped);
        var skipped = rows.Select(Dead).ToArray();
        int[] off = null;
        if (skipped.Contains(false))
        {
            try { off = run(); }
            catch (InvalidDataException) when (!CancelStack) { } // counts as failed
        }
        for (int r = 0; r < rows.Length; r++)
            if (skipped[r]) rows[r].Grades[i] = Grade.Skipped;
            else Judge(rows[r], i, off?[r] ?? -1);
        var grades = rows.Select(row => row.Grades[i]).ToArray();
        segments[unit] = grades.Contains(Grade.Fail) ? Grade.Fail : grades.Contains(Grade.Warn) ? Grade.Warn
            : grades.Contains(Grade.Pass) ? Grade.Pass : Grade.Skipped;
    }

    static int Spread(List<int> counts) => (counts.Max() - counts.Min()) / MeasureStep;

    // moves off: 0 passes, 1-2 warns, more (or -1, the test broke off) fails
    static void Judge(TestRow row, int i, int off)
    {
        row.Spreads[i] = off;
        row.Grades[i] = off == 0 ? Grade.Pass : off is 1 or 2 ? Grade.Warn : Grade.Fail;
    }

    // before a run: where the test is, and how long the rest takes if nothing more fails
    void Publish(int unit, string name, int run)
    {
        long now = System.Environment.TickCount64;
        // time a move takes besides the pause, as seen so far
        double overhead = moveCount > 20 ? (now - testStarted - pausedMs) / (double)moveCount : 110;
        double left = 0;
        for (int u = unit; u < segments.Length; u++)
        {
            if (segments[u] != Grade.Blank) continue;
            int runs = u == unit ? testReps - run + 1 : testReps;
            // rough number of moves in one run
            double moves = u < RangeUnit ? (u < WalkUnit ? lensMoves : 5.0 * lensMoves)
                : u < FocusUnit ? 2.0 * lensMoves : lensMoves / 2.0;
            int pause = u < WalkUnit ? SettlePause : u >= FocusUnit ? focusPause
                : Pauses[(u - WalkUnit) % Pauses.Length];
            left += runs * moves * (overhead + Math.Max(0, pause));
            if (u >= FocusUnit) left += runs * 2000; // autofocus itself
        }
        // the table as it stands, copied for the screen
        int column = unit < WalkUnit ? 0 : unit < FocusUnit ? (unit - WalkUnit) % Pauses.Length : unit - FocusUnit;
        int[] running = unit < WalkUnit ? [unit] : unit < RangeUnit ? [2, 3] : unit < FocusUnit ? [4, 5] : [6];
        var rows = testRows.Select(row => new TestRow
            { Name = row.Name, Grades = (Grade[])row.Grades.Clone(), Spreads = (int[])row.Spreads.Clone() }).ToArray();
        // a test that has already failed is not being run, even beside one that is
        if (!testFullest && unit < FocusUnit)
            foreach (int r in running)
                if (rows[r].Grades.Take(column).Any(g => g is Grade.Fail or Grade.Skipped))
                    rows[r].Grades[column] = Grade.Skipped;
        Progress = new TestProgress((Grade[])segments.Clone(), unit, (run - 1f) / testReps, name,
            rows, running.Where(r => rows[r].Grades[column] == Grade.Blank).ToArray(), column,
            run, testReps, testStarted, now, (long)left);
    }

    // setting up moves: all the way to one end
    void ToLimit(int direction)
    {
        phase = direction < 0 ? "go to near limit" : "go to far limit";
        for (int i = 0; i < 10; i++)
        {
            if (CancelStack) throw new InvalidDataException("cancelled");
            if (!Drive(direction * 32767)) return;
        }
        throw new InvalidDataException("lens did not report its limit");
    }

    // moves that are not counted; hitting a limit on the way shows up in the next count
    void Move(int direction, int steps, string name)
    {
        phase = name;
        for (int left = steps; left > 0; left -= MeasureStep)
        {
            Step();
            if (!Drive(direction * Math.Min(MeasureStep, left))) return;
        }
    }

    // steps to a limit, counted the same way as when measuring a position
    int Count(int direction, string name)
    {
        phase = name;
        int steps = 0;
        while (true)
        {
            Step();
            if (!Drive(direction * MeasureStep)) return steps;
            if ((steps += MeasureStep) > 80_000) throw new InvalidDataException("lens did not report its limit");
        }
    }

    void SaveLog(TestResults results)
    {
        try
        {
            var folder = ProjectSettings.GlobalizePath("user://tests");
            Directory.CreateDirectory(folder);
            results.Log = $"{folder}/focus_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
            File.WriteAllLines(results.Log, trace);
            File.WriteAllLines(Path.ChangeExtension(results.Log, ".txt"), results.Rows.Select(row =>
                $"{row.Name}: " + string.Join("  ", row.Grades.Select((g, i) =>
                    $"{(Pauses[i] < 0 ? "none" : Pauses[i])}={(g is Grade.Blank or Grade.Skipped ? "-" : $"{row.Spreads[i]} {g}")}"))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { results.Log = $"not saved: {e.Message}"; }
    }
}
