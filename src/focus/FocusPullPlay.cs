using System;
using System.Diagnostics;
using System.IO;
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

    // One timed transit, in moves of the size the walk test ran with, each sent when
    // the curve has come far enough. Returns how many ms too long it took.
    long Glide(int target, int transitMs, Ease ease)
    {
        int from = LensPosition, distance = Math.Abs(target - from), way = Math.Sign(target - from);
        var plan = FocusPull.Plan(distance, transitMs, ease, Calibration);
        int chunk = plan?.Speed.Step ?? MeasureStep, backlash = plan?.Speed.Backlash ?? Backlash;
        if (plan != null) pauseAfterMove = plan.Value.Pause;

        // take up the slack first; these steps do not count as movement
        if (distance >= 4 && backlash > 0 && heading != 0 && heading != way) Drive(way * backlash);
        var clock = Stopwatch.StartNew();
        int sent = 0;
        while (distance - sent >= 4) // the lens refuses tiny moves
        {
            Step();
            double t = Math.Min(1, clock.ElapsedMilliseconds / (double)transitMs);
            if (t < 1 && FocusPull.Curve(ease, t) * distance - sent < Math.Min(chunk, distance - sent) / 2.0)
            {
                Thread.Sleep(5);
                continue;
            }
            int by = Math.Min(chunk, distance - sent), at = LensPosition;
            LensPosition = -1; // unknown if the move fails
            bool moved = Drive(way * by);
            // arriving exactly at an end of the range is not a fault
            if (!moved && sent + by < distance) throw new InvalidDataException("focus hit its limit");
            LensPosition = at + way * by;
            sent += by;
        }
        long over = clock.ElapsedMilliseconds - transitMs;
        while (clock.ElapsedMilliseconds < transitMs) { Step(); Thread.Sleep(10); }
        return Math.Max(0, over);
    }
}
