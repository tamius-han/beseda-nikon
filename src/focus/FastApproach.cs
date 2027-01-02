using System;
using System.IO;
using System.Linq;

public partial class Camera
{
    // Going to a saved position in as little time as calibration allows. A move may be any
    // size up to a passed one: it is then given that speed's pause. Of the largest move
    // sizes to choose from, 40 included, the one that gets there soonest is taken.
    bool FastApproach(int goal)
    {
        var passed = Calibration.Where(s => s.Step >= MeasureStep)
            .Select(s => (Cal: s, Pause: s.Shortest(Grade.Pass) ?? s.Shortest(Grade.Warn)))
            .Where(s => s.Pause != null).OrderBy(s => s.Cal.Step).ToList();
        if (passed.Count == 0) return false;
        // the reference move to the near limit comes first, where that is what is set
        if (!FromLast || LensPosition < 0) Home();

        // one move, and the passed speed whose pause it takes
        (SpeedCal Cal, int? Pause) For(int size) => passed.First(s => s.Cal.Step >= size);
        double Cost(int size) => For(size).Cal.MoveMs + Math.Max(0, For(size).Pause.Value);
        int distance = Math.Abs(goal - LensPosition);
        int largest = passed.Select(s => s.Cal.Step)
            .MinBy(max => distance / max * Cost(max) + (distance % max >= 10 ? Cost(distance % max) : 0));

        int usual = pauseAfterMove;
        try
        {
            while (Math.Abs(goal - LensPosition) >= 10)
            {
                Step();
                int at = LensPosition, way = Math.Sign(goal - at), size = Math.Min(largest, Math.Abs(goal - at));
                var (cal, pause) = For(size);
                pauseAfterMove = pause.Value;
                if (cal.Backlash > 0 && heading != 0 && heading != way) Drive(way * cal.Backlash);
                LensPosition = -1; // unknown if the move fails
                // arriving exactly at an end of the range is not a fault
                if (!Drive(way * size) && Math.Abs(goal - at) != size) throw new InvalidDataException("focus hit its limit");
                LensPosition = at + way * size;
            }
        }
        finally { pauseAfterMove = usual; }
        return true;
    }
}
