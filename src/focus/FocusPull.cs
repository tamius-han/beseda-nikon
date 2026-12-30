using System;
using System.Linq;

// How fast a focus pull has to go, and whether the walk tests say the lens can do it.
// No Godot types in here.

public enum Ease { Linear, In, Out, InOut }

// the walk test results for one movement speed
// Tested: the pauses the grades in Walk belong to, longest first
public record SpeedCal(int Step, double MoveMs, int[] Tested, Grade[] Walk, int Backlash)
{
    // the grade at the longest tested pause not above this one, Blank if all were longer
    public Grade At(double pause)
    {
        int i = Array.FindIndex(Tested, p => p <= pause);
        return i < 0 ? Grade.Blank : Walk[i];
    }

    // shortest pause with a grade no worse than asked, null if none
    public int? Shortest(Grade worst)
    {
        for (int i = Walk.Length - 1; i >= 0; i--)
            if (Walk[i] == Grade.Pass || (worst == Grade.Warn && Walk[i] == Grade.Warn)) return Tested[i];
        return null;
    }

    // lens steps per millisecond with this pause between moves
    public double Speed(int pause) => Step / (MoveMs + Math.Max(0, pause));
}

public static class FocusPull
{
    const int Pause30 = 20, Pause60 = 10;

    public static double Curve(Ease ease, double t) => ease switch
    {
        Ease.In => t * t,
        Ease.Out => t * (2 - t),
        Ease.InOut => t * t * (3 - 2 * t),
        _ => t
    };

    // fastest point of the curve, in lens steps per millisecond
    static double Peak(int distance, int transitMs, Ease ease) =>
        distance / (double)Math.Max(1, transitMs) * ease switch { Ease.Linear => 1, Ease.InOut => 1.5, _ => 2 };

    // lens steps per millisecond the curve asks for at t (0..1)
    public static double SpeedAt(Ease ease, double t, int distance, int transitMs)
    {
        double a = Math.Max(0, t - 0.01), b = Math.Min(1, t + 0.01);
        return (Curve(ease, b) - Curve(ease, a)) / (b - a) * distance / Math.Max(1, transitMs);
    }

    // the t at which the curve has come this far (0..1)
    public static double TimeAt(Ease ease, double part)
    {
        double low = 0, high = 1;
        for (int i = 0; i < 30; i++)
        {
            double mid = (low + high) / 2;
            if (Curve(ease, mid) < part) low = mid; else high = mid;
        }
        return high;
    }

    // The smallest move size that keeps up with the speed wanted right now, among those
    // whose walks did no worse than the planned one. Small moves where the curve is gentle
    public static (SpeedCal Speed, int Pause) Now((SpeedCal Speed, int Pause) plan, double wanted, SpeedCal[] speeds)
    {
        var worst = plan.Speed.At(plan.Pause);
        foreach (var s in speeds.Where(s => s.Step < plan.Speed.Step).OrderBy(s => s.Step))
            if (s.Shortest(worst) is int pause && s.Speed(pause) >= wanted * 1.2) return (s, pause);
        return plan;
    }

    // accuracy when filming at 30 and at 60 fps; Blank = no calibration to tell from
    public static (Grade At30, Grade At60) Check(int distance, int transitMs, Ease ease, SpeedCal[] speeds)
    {
        if (distance == 0) return (Grade.Pass, Grade.Pass);
        speeds = speeds.Where(s => s.Step >= Camera.MeasureStep).ToArray(); // the walk-tested ones
        var slowest = speeds.MinBy(s => s.Step);
        if (slowest == null) return (Grade.Blank, Grade.Blank);
        double peak = Peak(distance, transitMs, ease);
        // the pause that moves of the slowest speed would need between them
        double pause = slowest.Step / peak - slowest.MoveMs;
        if (pause > Pause30)
        {
            var grade = slowest.At(pause);
            return (grade, grade);
        }
        Grade At(int frame)
        {
            var fast = speeds.Where(s => s.Speed(frame) >= peak).Select(s => s.At(frame)).ToList();
            return fast.Contains(Grade.Pass) ? Grade.Pass : fast.Contains(Grade.Warn) ? Grade.Warn
                : fast.Contains(Grade.Blank) ? Grade.Blank : Grade.Fail; // Blank = not tested
        }
        return (At(Pause30), At(Pause60));
    }

    // Move size and pause to play with: the shortest pause that passed the walk test, at the
    // smallest move size that keeps up; failing that, the shortest that did not fail. If
    // nothing keeps up, the fastest there is (and the transit runs late). null = no calibration
    public static (SpeedCal Speed, int Pause)? Plan(int distance, int transitMs, Ease ease, SpeedCal[] speeds)
    {
        double peak = Peak(distance, transitMs, ease);
        foreach (var worst in new[] { Grade.Pass, Grade.Warn })
            foreach (var s in speeds.OrderBy(s => s.Step))
                // small moves were only timed one by one: leave them some room
                if (s.Shortest(worst) is int pause && s.Speed(pause) >= peak * (s.Step < Camera.MeasureStep ? 1.15 : 1))
                    return (s, pause);
        var usable = speeds.Where(s => s.Shortest(Grade.Warn) != null).ToList();
        if (usable.Count == 0) return null;
        var best = usable.MaxBy(s => s.Speed(s.Shortest(Grade.Warn).Value));
        return (best, best.Shortest(Grade.Warn).Value);
    }
}
