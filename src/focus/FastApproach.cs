using System;
using System.IO;
using System.Linq;

public partial class Camera
{
    // Going to a saved position: cover the distance in the largest moves, with the shortest
    // pauses, that calibration passed. What is left over is done by MoveTo.
    bool FastApproach(int goal)
    {
        var sizes = Calibration.Where(s => s.Step >= MeasureStep)
            .Select(s => (s.Step, s.Backlash, Pause: s.Shortest(Grade.Pass) ?? s.Shortest(Grade.Warn), Speed: s))
            .Where(s => s.Pause != null).OrderByDescending(s => s.Speed.Speed(s.Pause.Value)).ToList();
        if (sizes.Count == 0) return false;
        // the reference move to the near limit comes first, where that is what is set
        if (!FromLast || LensPosition < 0) Home();
        int usual = pauseAfterMove;
        try
        {
            foreach (var size in sizes)
            {
                int way = Math.Sign(goal - LensPosition);
                if (Math.Abs(goal - LensPosition) < size.Step) continue;
                pauseAfterMove = size.Pause.Value;
                if (size.Backlash > 0 && heading != 0 && heading != way) Drive(way * size.Backlash);
                while (Math.Abs(goal - LensPosition) >= size.Step)
                {
                    Step();
                    int at = LensPosition;
                    LensPosition = -1; // unknown if the move fails
                    // arriving exactly at an end of the range is not a fault
                    if (!Drive(way * size.Step) && Math.Abs(goal - at) != size.Step)
                        throw new InvalidDataException("focus hit its limit");
                    LensPosition = at + way * size.Step;
                }
            }
        }
        finally { pauseAfterMove = usual; }
        return true;
    }
}
