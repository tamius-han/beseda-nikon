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
    public bool Gap; // the table leaves a space above this row
}

// everything found at one movement speed
public class SpeedResults
{
    public int Step;      // lens steps per move
    public List<TestRow> Rows = new();
    public int Backlash;  // lens steps
    public int? Pause;    // shortest pause every timing test passed with, -1 = no pause
    public int? FocusPause; // pause the focus test ran with
    public long WalkMs, WalkMoves; // time the walk moves took, without the pauses
    public double MoveMs => WalkMoves > 0 ? WalkMs / (double)WalkMoves : 110;
}

public class TestResults
{
    public string Model, Lens, Stopped = "", Log = "";
    public string Kind = "short"; // short, full, fullest or manual: part of the file name
    public List<SpeedResults> Speeds = new(); // fastest first, in the order tested
    public int[] Steps = Camera.Speeds; // the speeds this run covers
}

// what the progress screen shows; a new one is published before every run
// Running: the rows being tested now, at the pause in Column
public record TestProgress(Grade[] Segments, int Current, float Fraction, string Name,
    TestRow[] Rows, int[] Running, int Column, int Run, int Reps, long Started, long At, long Left)
{
    public string[] Columns { get; init; } // null = one column per pause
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

// Calibration: the same moves counted several times with shorter and shorter
// pauses between them. No backlash compensation here, this shows what the lens really does.
public partial class Camera
{
    // ms after each move; 0 still calls Sleep, -1 does not
    public static readonly int[] Pauses = [200, 150, 100, 50, 30, 20, 15, 10, 5, 2, 1, 0, -1];

    public volatile TestResults Results;
    public volatile TestProgress Progress;
    public static readonly string[] TestNames =
        ["Backlash at far", "Backlash at near", "Walk from near", "Walk from far", "Range near to far", "Range far to near",
            "Mixed walk from near", "Mixed walk from far", FocusRow];
    const int PerSpeed = 6, MixedMoves = 16; // the first PerSpeed tests run at every speed, the others once
    public const string FocusRow = "Focus test";
    public static readonly int[] Speeds = [480, 240, 120, MeasureStep]; // steps per move, fastest first
    const int MinMoves = 8; // fewer moves across the lens range tell nothing
    const int Walks = 6, Points = 5;
    TestResults testResults;
    List<TestRow> testRows; // of the speed being tested
    int testStep;           // and its steps per move
    bool testFullest, quick; // quick: the short test
    Grade[] segments; // one block per speed (backlash at far and near, every pause for walks and range), then the focus points
    int focusPause = 50;
    long testStarted, moveCount, pausedMs;
    int testReps;
    List<string> trace; // one line per lens move while testing, else null
    string phase = "";
    readonly Dictionary<int, int> countOffsets = new(); // per end, see CountOffset

    static int WalkUnit => 2;
    static int RangeUnit => 2 + Pauses.Length;
    static int MixedUnit => Block;
    static int FocusUnit => Block + Pauses.Length;
    static int Block => 2 + 2 * Pauses.Length; // what runs once, with the last speed, comes after all blocks
    static int Once => Pauses.Length + Points;
    int Offset => Array.IndexOf(testResults.Steps, testStep) * Block; // where this speed's segments start
    static string Label(int pause) => pause < 0 ? "no pause" : $"{pause} ms pause";

    // the table: each timing test with a row per speed, then the focus test; blank where not tested yet
    public static TestRow[] TableRows(TestResults results)
    {
        var steps = results?.Steps ?? Speeds;
        TestRow Copy(int s, int t, string name)
        {
            var from = results != null && s < results.Speeds.Count ? results.Speeds[s].Rows[t] : new TestRow();
            return new TestRow { Name = name, Gap = name == FocusRow,
                Grades = (Grade[])from.Grades.Clone(), Spreads = (int[])from.Spreads.Clone() };
        }
        return TestNames.Take(PerSpeed).SelectMany((name, t) => steps.Select((step, s) => Copy(s, t, $"{name}  {step}")))
            .Concat(TestNames.Skip(PerSpeed).Select((name, t) => Copy(steps.Length - 1, PerSpeed + t, name))).ToArray();
    }

    // Passed cleanly at a faster speed: the short test then runs it once, the full one twice.
    // The mixed walks count any speed of their plain walk.
    bool Proven(int row, int i) => !testFullest && testResults.Speeds.Any(s => row < PerSpeed
        ? s.Step > testStep && s.Rows[row].Grades[i] == Grade.Pass
        : s.Rows[row - 4].Grades[i] == Grade.Pass);
    int ProvenRuns => quick ? 1 : 2;
    int Runs(int row, int i) => Proven(row, i) ? ProvenRuns : testReps;

    // spots: x, y, zoom area of every focus point the user picked
    void ReliabilityTest(int reps, bool fullest, uint[] spots)
    {
        trace = new() { "phase,steps,response,milliseconds,busy_polls,false_end,pause" };
        var results = testResults = new TestResults { Model = Model, Lens = LensName };
        (testFullest, quick) = (fullest, !fullest && reps < 10);
        results.Kind = fullest ? "fullest" : quick ? "short" : "full";
        Results = null;
        segments = new Grade[Speeds.Length * Block + Once];
        (testStarted, moveCount, pausedMs, testReps, focusPause) = (System.Environment.TickCount64, 0, 0, reps, 50);
        Progress = null;
        countOffsets.Clear();
        try
        {
            pauseAfterMove = SettlePause;
            LensPosition = -1;
            CountRange();
            // a short lens range cannot take the top speed: use the fastest it can, if still above the next one
            int fastest = Math.Min(Speeds[0], FocusRange / MinMoves / MeasureStep * MeasureStep); // counted at the slowest
            results.Steps = fastest > Speeds[1] ? [fastest, .. Speeds[1..]] : Speeds[1..];
            segments = new Grade[results.Steps.Length * Block + Once];
            foreach (int step in results.Steps) TestSpeed(step, spots);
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

    void TestSpeed(int step, uint[] spots)
    {
        testStep = step;
        var speed = new SpeedResults { Step = step };
        testRows = speed.Rows;
        foreach (var name in TestNames) speed.Rows.Add(new TestRow { Name = name });
        testResults.Speeds.Add(speed);
        TestRow backFar = testRows[0], backNear = testRows[1], focus = testRows[^1];
        TestRow[] walks = [testRows[2], testRows[3]], ranges = [testRows[4], testRows[5]];
        var timing = walks.Concat(ranges).ToArray();
        List<int> deviations = new();
        int reps = testReps, moves = FocusRange / step;
        if (moves < MinMoves) // too few moves in this lens to tell anything at this speed
        {
            foreach (var row in testRows) Array.Fill(row.Grades, Grade.Skipped);
            Array.Fill(segments, Grade.Skipped, Offset, Block + (step == MeasureStep ? Once : 0));
            return;
        }
        try
        {
            // backlash: from a limit, a random way towards the other one, and count back
            foreach (var (row, limit) in new[] { (backFar, 1), (backNear, -1) })
            {
                List<int> found = new();
                for (int r = 1; r <= reps; r++)
                {
                    Publish(limit > 0 ? 0 : 1, row.Name, r, reps);
                    pauseAfterMove = SettlePause;
                    ToLimit(limit);
                    int away = Random.Shared.Next(3, Math.Max(4, moves - 3)) * step;
                    Move(-limit, away, $"{r} {row.Name} away");
                    found.Add(Count(limit, $"{r} {row.Name} back") - away);
                }
                Judge(row, 0, Spread(found));
                segments[Offset + (limit > 0 ? 0 : 1)] = row.Grades[0];
                deviations.AddRange(found);
            }

            // each test goes through all its pauses before the next one starts
            for (int i = 0; i < Pauses.Length; i++)
            {
                int pause = Pauses[i];
                Level(i, walks, WalkUnit + i, () =>
                {
                    int[] worst = [0, 0], runs = [Runs(2, i), Runs(3, i)];
                    int most = runs.Max();
                    for (int r = 1; r <= most; r++)
                    {
                        Publish(WalkUnit + i, $"Random walk, {Label(pause)}", r, most);
                        // from the near end, then from the far end
                        for (int w = 0; w < 2; w++)
                            if (r <= runs[w])
                                worst[w] = Math.Max(worst[w], Walk(w == 0 ? -1 : 1, moves, pause, $"{r} {walks[w].Name}"));
                    }
                    return worst;
                });
            }
            (int up, int down)? reference = null; // crossed slowly, for reduced runs to compare with
            int most = (moves - 1) * step; // stops short of the other end, the rest is counted
            (int up, int down) Cross(string name)
            {
                Move(1, most, name + " near to far");
                int up = Count(1, name + " near to far, rest");
                Move(-1, most, name + " far to near");
                return (up, Count(-1, name + " far to near, rest"));
            }
            for (int i = 0; i < Pauses.Length; i++)
            {
                int pause = Pauses[i];
                Level(i, ranges, RangeUnit + i, () =>
                {
                    int runs = Math.Max(Runs(4, i), Runs(5, i)); // there and back go together
                    pauseAfterMove = SettlePause;
                    ToLimit(-1);
                    List<int> up = new(), down = new();
                    if (runs < reps) // too few runs to trust their spread alone
                    {
                        reference ??= Cross("reference");
                        up.Add(reference.Value.up);
                        down.Add(reference.Value.down);
                    }
                    pauseAfterMove = pause;
                    for (int r = 1; r <= runs; r++)
                    {
                        Publish(RangeUnit + i, $"Range, {Label(pause)}", r, runs);
                        var (there, back) = Cross($"{r}");
                        up.Add(there);
                        down.Add(back);
                    }
                    return [Spread(up), Spread(down)];
                });
            }
            if (step == MeasureStep) MixedWalks(testRows.GetRange(PerSpeed, 2).ToArray());
            if (step == MeasureStep) FocusTestPoints(speed, focus, timing, spots, moves, reps); // once is enough
        }
        finally
        {
            // a backlash that does not repeat is not worth saving
            if (deviations.Count > 0 && backFar.Grades[0] != Grade.Fail && backNear.Grades[0] != Grade.Fail)
                speed.Backlash = Math.Max(0, deviations.Order().ElementAt(deviations.Count / 2));
            for (int i = 0; i < Pauses.Length; i++)
                if (timing.All(row => row.Grades[i] == Grade.Pass)) speed.Pause = Pauses[i];
        }
    }

    // How far a count comes out from the true distance when nothing went wrong, in lens
    // steps. The walks leave the end by half a counting move, and whether the move that
    // runs into the stop on the way back is counted depends on the lens. So it is measured:
    // straight out and back with the safe pause, the middle of three tries.
    int CountOffset(int end)
    {
        if (countOffsets.TryGetValue(end, out var known)) return known;
        int away = Math.Clamp(FocusRange / MeasureStep - 2, 1, 10) * MeasureStep, pause = pauseAfterMove;
        List<int> found = new();
        for (int r = 1; r <= 3; r++)
        {
            pauseAfterMove = SettlePause;
            ToLimit(end);
            Move(-end, MeasureStep / 2, "count reference");
            Move(-end, away, "count reference", MeasureStep);
            found.Add(Count(end, "count reference back", true) - away);
        }
        pauseAfterMove = pause;
        // more than one counting move is not a matter of rounding: leave that to show
        int offset = Math.Clamp(found.Order().ElementAt(1), -MeasureStep, MeasureStep);
        trace?.Add($"count offset at {(end < 0 ? "near" : "far")} end,{offset},tries {string.Join(" ", found)}");
        return countOffsets[end] = offset;
    }

    // From one end: random moves inside the range, then count back to that end.
    // Returns how far off the count is.
    int Walk(int end, int moves, int pause, string name, int points = Walks)
    {
        int offset = CountOffset(end);
        pauseAfterMove = SettlePause;
        ToLimit(end);
        pauseAfterMove = pause;
        // half a counting move more, so that the count back does not end on a rounding edge
        Move(-end, MeasureStep / 2, name);
        int at = 0; // whole moves away from the end
        var speed = testResults.Speeds[^1];
        long began = System.Environment.TickCount64, pausedBefore = pausedMs, movesBefore = moveCount;
        for (int i = 0; i < points; i++)
        {
            int to;
            do to = Random.Shared.Next(1, moves - 1); while (to == at);
            Move(to > at ? -end : end, Math.Abs(to - at) * testStep, name);
            at = to;
        }
        speed.WalkMs += Math.Max(0, System.Environment.TickCount64 - began - (pausedMs - pausedBefore));
        speed.WalkMoves += moveCount - movesBefore;
        return Off(Count(end, name + " back") - offset - at * testStep, name);
    }

    // the same with more moves, each at one of the run's speeds picked at random
    int MixedWalk(int end, int pause, string name)
    {
        int offset = CountOffset(end);
        pauseAfterMove = SettlePause;
        ToLimit(end);
        pauseAfterMove = pause;
        Move(-end, MeasureStep / 2, name);
        int at = 0, far = FocusRange / MeasureStep - 2; // in counting moves
        var steps = testResults.Steps;
        for (int i = 0; i < MixedMoves; i++)
        {
            int to;
            do to = Random.Shared.Next(1, far); while (to == at);
            Move(to > at ? -end : end, Math.Abs(to - at) * MeasureStep, name, steps[Random.Shared.Next(steps.Length)]);
            at = to;
        }
        return Off(Count(end, name + " back", true) - offset - at * MeasureStep, name);
    }

    // in moves; the log keeps which way it was off
    int Off(int steps, string name)
    {
        trace?.Add($"{name} off,{steps}");
        return Math.Abs(steps) / MeasureStep;
    }

    void MixedWalks(TestRow[] rows)
    {
        for (int i = 0; i < Pauses.Length; i++)
        {
            int pause = Pauses[i];
            Level(i, rows, MixedUnit + i, () =>
            {
                int[] worst = [0, 0], runs = [Runs(PerSpeed, i), Runs(PerSpeed + 1, i)];
                int most = runs.Max();
                for (int r = 1; r <= most; r++)
                {
                    Publish(MixedUnit + i, $"Mixed speed walk, {Label(pause)}", r, most);
                    for (int w = 0; w < 2; w++)
                        if (r <= runs[w])
                            worst[w] = Math.Max(worst[w], MixedWalk(w == 0 ? -1 : 1, pause, $"{r} {rows[w].Name}"));
                }
                return worst;
            });
        }
    }

    // How well autofocus finds the same spot again: focus each chosen point over and over,
    // counting to the closer end stop. Run with the second shortest pause no timing test
    // failed; changes no calibration.
    void FocusTestPoints(SpeedResults speed, TestRow row, TestRow[] timing, uint[] spots, int moves, int reps)
    {
        var usable = Enumerable.Range(0, Pauses.Length)
            .Where(i => timing.All(t => t.Grades[i] is Grade.Pass or Grade.Warn)).ToArray();
        if (usable.Length == 0)
        {
            for (int p = 0; p < Points; p++) row.Grades[p] = segments[Offset + FocusUnit + p] = Grade.Skipped;
            return;
        }
        int pause = Pauses[usable[^Math.Min(2, usable.Length)]];
        speed.FocusPause = focusPause = pause;
        for (int p = 0; p < Points; p++)
        {
            uint x = spots[3 * p], y = spots[3 * p + 1], area = spots[3 * p + 2];
            try
            {
                Publish(FocusUnit + p, $"Focus point {p + 1}, {Label(pause)}", 1, reps);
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
                    Publish(FocusUnit + p, $"Focus point {p + 1}, {Label(pause)}", r, reps);
                    pauseAfterMove = pause;
                    FocusOn(x, y, area); // every time starting at that end stop
                    found.Add(Count(end, $"{r} focus point {p + 1}"));
                }
                Judge(row, p, Spread(found));
            }
            catch (InvalidDataException) when (!CancelStack) { Judge(row, p, -1); }
            segments[Offset + FocusUnit + p] = row.Grades[p];
        }
    }

    // one group of tests at one pause; a test that failed is not tried with shorter ones.
    // run returns how far off each row is, in moves
    void Level(int i, TestRow[] rows, int unit, Func<int[]> run)
    {
        bool Dead(TestRow row) => !testFullest && row.Grades.Take(i).Any(g => g is Grade.Fail or Grade.Skipped);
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
        segments[Offset + unit] = grades.Contains(Grade.Fail) ? Grade.Fail : grades.Contains(Grade.Warn) ? Grade.Warn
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
    void Publish(int unit, string name, int run, int runsHere)
    {
        long now = System.Environment.TickCount64;
        // time a move takes besides the pause, as seen so far
        double overhead = moveCount > 20 ? (now - testStarted - pausedMs) / (double)moveCount : 110;
        double left = 0;
        int current = Offset + unit;
        int[] steps = testResults.Steps;
        for (int s = current; s < segments.Length; s++)
        {
            if (segments[s] != Grade.Blank) continue;
            int speed = Math.Min(s / Block, steps.Length - 1); // what runs once belongs to the last one
            int u = s - speed * Block, step = steps[speed];
            int runs = s == current ? runsHere - run + 1 : testReps;
            // the shorter tests may well need fewer runs of what already passed
            if (s != current && !testFullest && u >= WalkUnit && u < FocusUnit)
            {
                int i = (u - WalkUnit) % Pauses.Length, row = u >= RangeUnit && u < Block ? 4 : 2;
                if (testResults.Speeds.Any(v => v.Rows[row].Grades[i] == Grade.Pass && v.Rows[row + 1].Grades[i] == Grade.Pass))
                    runs = ProvenRuns;
            }
            // rough number of moves in one run: walking about, and counting at the slowest speed
            double range = FocusRange, all = range / MeasureStep;
            var (moving, counting) = u < WalkUnit ? (range / step / 2, all / 2)
                : u < RangeUnit ? (4.0 * range / step, all)
                : u < Block ? (2.0 * range / step, 2.0 * step / MeasureStep)
                : u < FocusUnit ? (10.0 * range / step, all)
                : (0.0, all / 2);
            int pause = u < WalkUnit ? SettlePause : u >= FocusUnit ? focusPause
                : Pauses[(u - WalkUnit) % Pauses.Length];
            int countPause = step == MeasureStep && u < MixedUnit ? pause : u >= FocusUnit ? focusPause : SettlePause;
            left += runs * (moving * (overhead + Math.Max(0, pause)) + counting * (overhead + Math.Max(0, countPause)));
            if (u >= FocusUnit) left += runs * 2000; // autofocus itself
        }
        // the table as it stands, copied for the screen
        int column = unit < WalkUnit ? 0 : unit < Block ? (unit - WalkUnit) % Pauses.Length
            : unit < FocusUnit ? unit - MixedUnit : unit - FocusUnit;
        int[] tests = unit < WalkUnit ? [unit] : unit < RangeUnit ? [2, 3] : unit < Block ? [4, 5]
            : unit < FocusUnit ? [6, 7] : [8];
        var rows = TableRows(testResults);
        var running = tests.Select(t => t >= PerSpeed ? PerSpeed * steps.Length + t - PerSpeed
            : t * steps.Length + Array.IndexOf(steps, testStep)).ToArray();
        // a test that has already failed is not being run, even beside one that is
        if (!testFullest && unit < FocusUnit)
            foreach (int r in running)
                if (rows[r].Grades.Take(column).Any(g => g is Grade.Fail or Grade.Skipped))
                    rows[r].Grades[column] = Grade.Skipped;
        Progress = new TestProgress((Grade[])segments.Clone(), current, (run - 1f) / runsHere,
            unit < Block ? $"Speed {testStep}: {name}" : name,
            rows, running.Where(r => rows[r].Grades[column] == Grade.Blank).ToArray(), column,
            run, runsHere, testStarted, now, (long)left);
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
    void Move(int direction, int steps, string name, int speed = 0)
    {
        if (speed == 0) speed = testStep;
        phase = name;
        for (int left = steps; left > 0; left -= speed)
        {
            Step();
            if (!Drive(direction * Math.Min(speed, left))) return;
        }
    }

    // Steps to a limit, counted the same way as when measuring a position: at the slowest speed.
    // settled: with the safe pause, so that only the moves before it are on trial
    int Count(int direction, string name, bool? settled = null)
    {
        phase = name;
        int steps = 0, pause = pauseAfterMove;
        if (settled ?? testStep != MeasureStep) pauseAfterMove = SettlePause;
        try
        {
            while (true)
            {
                Step();
                if (!Drive(direction * MeasureStep)) return steps;
                if ((steps += MeasureStep) > 80_000) throw new InvalidDataException("lens did not report its limit");
            }
        }
        finally { pauseAfterMove = pause; }
    }

    void SaveLog(TestResults results)
    {
        try
        {
            var folder = ProjectSettings.GlobalizePath("user://tests");
            Directory.CreateDirectory(folder);
            results.Log = $"{folder}/focus_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
            File.WriteAllLines(results.Log, trace);
            File.WriteAllLines(Path.ChangeExtension(results.Log, ".txt"), results.Kind == "manual"
                ? results.Speeds.SelectMany(speed => speed.Rows.Select(row =>
                    $"speed {speed.Step}, pause {speed.Pause}, {row.Name}: {row.Spreads[0]} {row.Grades[0]}"))
                : results.Speeds.SelectMany(speed => speed.Rows.Where((_, t) => speed.Step == MeasureStep || t < PerSpeed).Select(row =>
                $"speed {speed.Step}, {row.Name}: " + string.Join("  ", row.Grades.Select((g, i) =>
                    $"{(Pauses[i] < 0 ? "none" : Pauses[i])}={(g is Grade.Blank or Grade.Skipped ? "-" : $"{row.Spreads[i]} {g}")}")))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { results.Log = $"not saved: {e.Message}"; }
    }
}
