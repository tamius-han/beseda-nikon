using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

// what playback is doing: heading to position Index, or holding there. Start = tick count,
// Ms = how long the stage should take (0 = not set)
public record PlayStage(int Index, bool Moving, long Start, int Ms);

// playing the positions back, on the camera thread
public partial class Camera
{
    public volatile PlayStage Stage; // null when not playing
    public volatile SpeedCal[] Calibration = []; // walk test results for this lens

    // a = target, transit ms, hold ms, ease for every position, in playing order
    void Play(uint[] a)
    {
        int usual = pauseAfterMove, count = a.Length / 4;
        bool done = false;
        Message = ""; // the overlay shows the progress
        long late = 0; // the worst transit overrun
        try
        {
            for (int i = 0; i < count; i++)
            {
                int target = (int)a[4 * i];
                Stage = new(i, true, Environment.TickCount64, i == 0 ? 0 : (int)a[4 * i + 1]);
                if (i == 0) MoveTo(target); // no transit time: straight there
                else late = Math.Max(late, Glide(target, (int)a[4 * i + 1], (Ease)a[4 * i + 3]));
                pauseAfterMove = usual;
                Stage = new(i, false, Environment.TickCount64, (int)a[4 * i + 2]);
                for (var held = Stopwatch.StartNew(); held.ElapsedMilliseconds < a[4 * i + 2]; Thread.Sleep(10)) Step();
            }
            done = true;
            Message = late > 500 ? $"sequence finished, lens ran up to {late / 1000.0:0.0} s late" : "sequence finished";
        }
        catch (InvalidDataException e) { Message = $"sequence stopped: {e.Message}"; }
        finally
        {
            pauseAfterMove = usual;
            Stage = null;
            StackFailed = !done && !CancelStack;
            Stacking = false;
        }
    }

    // One timed transit, in moves of sizes the walk tests ran with. Each is sent when the
    // curve reaches its middle. Returns how many ms too long it took.
    long Glide(int target, int transitMs, Ease ease)
    {
        int from = LensPosition, distance = Math.Abs(target - from), way = Math.Sign(target - from);
        var plan = FocusPull.Plan(distance, transitMs, ease, Calibration);
        int backlash = plan?.Speed.Backlash ?? Backlash;
        if (plan != null) pauseAfterMove = plan.Value.Pause;

        // the lens refuses tiny moves, unless the smallest step test found that it takes them
        int least = Calibration.Where(s => s.Step < MeasureStep).Select(s => s.Step).DefaultIfEmpty(4).Min();

        // take up the slack first; these steps do not count as movement
        if (distance >= least && backlash > 0 && heading != 0 && heading != way) Drive(way * backlash);
        var clock = Stopwatch.StartNew();
        int sent = 0;
        long free = 0, frame = 30; // when the next move may start; how long a preview frame takes
        pollMs = 4;
        long shown = 0; // when the last preview frame came
        try
        {
            while (distance - sent >= least)
            {
                int chunk = MeasureStep;
                double cycle = 0; // the move and its pause, as the walk tests timed them
                if (plan is { } usual)
                {
                    double t = Math.Min(1, clock.ElapsedMilliseconds / (double)transitMs);
                    // behind the curve: the planned size, to catch up
                    var use = FocusPull.Curve(ease, t) * distance - sent > usual.Speed.Step ? usual
                        : FocusPull.Now(usual, FocusPull.SpeedAt(ease, FocusPull.TimeAt(ease, sent / (double)distance), distance, transitMs), Calibration);
                    chunk = use.Speed.Step;
                    pauseAfterMove = use.Pause;
                    cycle = use.Speed.MoveMs + Math.Max(0, use.Pause);
                }
                int by = Math.Min(chunk, distance - sent), at = LensPosition;
                long due = (long)(FocusPull.TimeAt(ease, (sent + by / 2.0) / distance) * transitMs);
                Until(clock, Math.Max(due, free), ref frame, ref shown);

                long began = clock.ElapsedMilliseconds;
                LensPosition = -1; // unknown if the move fails
                bool moved = Drive(way * by);
                // arriving exactly at an end of the range is not a fault
                if (!moved && sent + by < distance) throw new InvalidDataException("focus hit its limit");
                LensPosition = at + way * by;
                sent += by;
                free = began + (long)cycle; // never closer together than tested
            }
        }
        finally { pollMs = 20; }
        long over = clock.ElapsedMilliseconds - transitMs;
        while (clock.ElapsedMilliseconds < transitMs) { Step(); Thread.Sleep(10); }
        return Math.Max(0, over);
    }

    // Wait for a moment, showing preview frames only while there is time for a whole one,
    // so that a frame never makes a move late
    void Until(Stopwatch clock, long due, ref long frame, ref long shown)
    {
        // small moves follow each other closely: do not let the preview stand still for long
        if (clock.ElapsedMilliseconds - shown > 300)
        {
            Step();
            shown = clock.ElapsedMilliseconds;
        }
        while (clock.ElapsedMilliseconds < due)
        {
            if (CancelStack) throw new InvalidDataException("cancelled");
            long left = due - clock.ElapsedMilliseconds;
            if (left > frame + 5)
            {
                long began = clock.ElapsedMilliseconds;
                Step();
                shown = clock.ElapsedMilliseconds;
                frame = shown - began;
            }
            else Thread.Sleep((int)Math.Min(left, 2));
        }
        if (CancelStack) throw new InvalidDataException("cancelled");
    }
}
