using System;
using System.Linq;

// How fast a focus pull has to go, and whether the walk tests say the lens can do it.
// No Godot types in here.

public enum Ease { Linear, In, Out, InOut }

// the walk test results for one movement speed
public record SpeedCal(int Step, double MoveMs, Grade[] Walk, int Backlash)
{
    // shortest pause with a grade no worse than asked, null if none
    public int? Shortest(Grade worst)
    {
        for (int i = Walk.Length - 1; i >= 0; i--)
            if (Walk[i] == Grade.Pass || (worst == Grade.Warn && Walk[i] == Grade.Warn)) return Camera.Pauses[i];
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

    // accuracy when filming at 30 and at 60 fps; Blank = no calibration to tell from
    public static (Grade At30, Grade At60) Check(int distance, int transitMs, Ease ease, SpeedCal[] speeds)
    {
        if (distance == 0) return (Grade.Pass, Grade.Pass);
        var slowest = speeds.MinBy(s => s.Step);
        if (slowest == null) return (Grade.Blank, Grade.Blank);
        double peak = Peak(distance, transitMs, ease);
        // the pause that moves of the slowest speed would need between them
        double pause = slowest.Step / peak - slowest.MoveMs;
        if (pause > Pause30)
        {
            var grade = slowest.Walk[Array.FindIndex(Camera.Pauses, p => p <= pause)];
            return (grade, grade);
        }
        Grade At(int frame)
        {
            int i = Array.IndexOf(Camera.Pauses, frame);
            var fast = speeds.Where(s => s.Speed(frame) >= peak).Select(s => s.Walk[i]).ToList();
            return fast.Contains(Grade.Pass) ? Grade.Pass : fast.Contains(Grade.Warn) ? Grade.Warn : Grade.Fail;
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
                if (s.Shortest(worst) is int pause && s.Speed(pause) >= peak) return (s, pause);
        var usable = speeds.Where(s => s.Shortest(Grade.Warn) != null).ToList();
        if (usable.Count == 0) return null;
        var best = usable.MaxBy(s => s.Speed(s.Shortest(Grade.Warn).Value));
        return (best, best.Shortest(Grade.Warn).Value);
    }
}
