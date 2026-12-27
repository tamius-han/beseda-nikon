using Godot;
using System;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using System.Linq;

public partial class Camera
{
    // ---- manual mode: positions are steps from the near limit ----

    const int MeasureStep = 40; // measuring and zooming to a point move in these
    public volatile bool FromLast; // zoom from where the lens is, not from the near limit
    public volatile int Measured = -1; // result of MeasurePosition

    public volatile int Backlash; // steps lost when the lens changes direction
    int heading; // way the lens last moved: -1 nearer, 1 farther, 0 unknown

    // measure where the lens is now, then zoom back there
    void MeasurePosition(bool remeasureRange)
    {
        try
        {
            Message = "measuring position ...   (B stops)";
            LensPosition = -1;
            int steps = Distance();
            LensPosition = 0;
            Measured = steps;
            if (remeasureRange) CountRange();
            MoveTo(steps, remeasureRange); // the range is counted in bigger moves
            Message = "position saved";
        }
        catch (InvalidDataException e) { Message = e.Message; }
        finally { Stacking = false; }
    }

    // count the lens range once, then park at the far limit
    void MeasureRange()
    {
        try
        {
            CountRange();
            Message = "lens at far limit";
        }
        catch (InvalidDataException e) { LensPosition = -1; Message = e.Message; }
        finally { Stacking = false; }
    }

    // from the near limit to the far one, where it leaves the lens
    void CountRange()
    {
        Message = "measuring lens range...   (B stops)";
        Home();
        int range = 0;
        while (Drive(200)) { Step(); range += 200; if (range > 80_000) throw new InvalidDataException("lens did not report its limit"); }
        FocusRange = range;
        LensPosition = range;
    }

    // before a change of direction, move the extra steps that do not move the lens
    void TakeUp(int direction)
    {
        if (Backlash > 0 && heading != 0 && heading != direction) Drive(direction * Backlash);
    }

    // at measuring speed, either out from the near limit or straight from where the lens is
    void MoveTo(int target, bool fromNearLimit = false)
    {
        if (fromNearLimit || !FromLast || LensPosition < 0) Home();
        if (Math.Abs(target - LensPosition) >= 10) TakeUp(Math.Sign(target - LensPosition));
        while (Math.Abs(target - LensPosition) >= 10)
        {
            Step();
            int at = LensPosition, by = Math.Clamp(target - at, -MeasureStep, MeasureStep);
            LensPosition = -1; // unknown if the move fails
            if (!Drive(by)) throw new InvalidDataException("focus hit its limit");
            LensPosition = at + by;
        }
    }

    // recall the position picked in the list (live view carries on between moves)
    void SeekGoal()
    {
        int goal = Goal;
        if (goal < 0) return;
        CancelStack = false;
        try
        {
            if (LensPosition < 0 || Math.Abs(goal - LensPosition) >= 10)
            {
                MoveTo(goal);
                Message = "";
            }
        }
        catch (InvalidDataException e) { Message = e.Message; }
        if (Goal == goal) Goal = -1; // unless another position was picked meanwhile
    }

    // keep the preview running, and allow B to stop
    void Step()
    {
        if (CancelStack) throw new InvalidDataException("cancelled");
        Grab();
    }

    // ---- AF mode: positions are spots on the picture ----

    // Order matters: point, zoom, let the picture settle, and only then focus
    void FocusOn(uint x, uint y, uint area)
    {
        zoomWanted = -1;
        io.Transact(0x9205, [x, y]); // the zoomed view is centred on the point
        ushort rc = 0x2019;
        for (long end = System.Environment.TickCount64 + 5000; System.Environment.TickCount64 < end; Thread.Sleep(100))
        {
            rc = io.Transact(0x1016, [0xD1BD], BitConverter.GetBytes((ushort)area)).code;
            if (rc == 0x2001 || (area == 0 && ReadProp(0xD1BD)?.Current == 0)) { rc = 0x2001; break; }
            Grab();
        }
        if (rc != 0x2001) throw new InvalidDataException($"camera zoom refused (0x{rc:X4})");
        Ready();
        io.Transact(0x9205, [x, y]);
        Settle(250);
        AutoFocus();
        Settle(100);
        AutoFocus(); // a second pass corrects a near miss
    }

    // wait, with the preview running
    void Settle(int ms)
    {
        for (long end = System.Environment.TickCount64 + ms; System.Environment.TickCount64 < end; Thread.Sleep(30))
            Grab();
    }

    public volatile int[] Distances; // result of MeasureDistances

    // a = x, y, zoom area of every position
    void MeasureDistances(uint[] a)
    {
        try
        {
            var result = new int[a.Length / 3];
            for (int i = 0; i < result.Length; i++)
            {
                Message = $"measuring distance ... {i + 1}/{result.Length}   (B stops)";
                Step();
                FocusOn(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);
                result[i] = Distance();
            }
            Distances = result;
            Message = "positions ordered";
        }
        catch (InvalidDataException e) { Message = e.Message; }
        finally { LensPosition = -1; Stacking = false; }
    }

    // like Do(0x90C1), but the preview keeps running while the camera focuses
    void AutoFocus()
    {
        heading = 0; // the camera picks the direction
        endReached = 0;
        ushort rc = 0x2019;
        for (int i = 0; i < 100 && rc == 0x2019; i++, Thread.Sleep(30))
            rc = io.Transact(0x90C1, []).code;
        for (long end = System.Environment.TickCount64 + 8000; rc == 0x2001 && System.Environment.TickCount64 < end; Thread.Sleep(30))
        {
            Grab();
            var state = io.Transact(0x90C8, []).code;
            if (state != 0x2019) { rc = state; break; }
        }
        if (rc != 0x2001) throw new InvalidDataException($"could not focus (0x{rc:X4})");
        Grab();
    }

    // a = x, y, zoom area of the selected position
    void Recall(uint[] a)
    {
        // several quick presses: only the latest selection matters
        if (Commands.Any(c => c.name == "recall")) return;
        LensPosition = -1;
        try { FocusOn(a[0], a[1], a[2]); }
        catch (InvalidDataException e) { Message = e.Message; }
    }

    // steps from the current focus to the near limit: larger means farther away
    int Distance()
    {
        int steps = 0;
        while (Drive(-MeasureStep)) { Step(); steps += MeasureStep; if (steps > 80_000) throw new InvalidDataException("lens did not report its limit"); }
        return steps;
    }

    // ---- lens backlash calibration ----

    public volatile int CalDistance = -1, CalBacklash = -1; // results, -1 = failed

    void MeasureClose()
    {
        try
        {
            Message = "measuring position ...";
            LensPosition = -1;
            CalDistance = Distance();
            LensPosition = 0;
        }
        catch (InvalidDataException e) { Message = e.Message; }
        finally { Stacking = false; }
    }

    // a = x, y, zoom area, distance of the close point, then x, y, zoom area of the far one.
    // Focus on the closer point, zoom out to the farther one and measure it again.
    void CalibrateBacklash(uint[] a)
    {
        try
        {
            Message = "measuring position ...";
            LensPosition = -1;
            var first = (x: a[0], y: a[1], area: a[2], distance: (int)a[3]);
            var second = (x: a[4], y: a[5], area: a[6], distance: Distance());
            var (near, far) = first.distance <= second.distance ? (first, second) : (second, first);
            if (far.distance - near.distance < 2 * MeasureStep)
                throw new InvalidDataException("the two points are at the same distance");
            Message = "calibrating lens backlash ...";
            FocusOn(near.x, near.y, near.area);
            for (int left = far.distance - near.distance; left > 0; left -= MeasureStep)
            {
                Step();
                if (!Drive(Math.Min(MeasureStep, left))) throw new InvalidDataException("focus hit its limit");
            }
            Settle(250);
            CalBacklash = Math.Max(0, far.distance - Distance());
            LensPosition = 0;
        }
        catch (InvalidDataException e) { Message = e.Message; }
        finally { Stacking = false; }
    }

    HashSet<uint> CardObjects()
    {
        var (rc, d) = io.Transact(0x1007, [0xFFFFFFFF, 0, 0]); // GetObjectHandles
        var set = new HashSet<uint>();
        if (rc == 0x2001)
            for (int i = 4; i + 3 < d.Length; i += 4) set.Add(BitConverter.ToUInt32(d, i));
        return set;
    }

    // file number of a card object, from its name such as DSC_1234.NEF
    int FileNumber(uint handle)
    {
        var (rc, d) = io.Transact(0x1008, [handle]); // GetObjectInfo
        if (rc != 0x2001 || d.Length < 54) return -1;
        var name = System.Text.Encoding.Unicode.GetString(d, 53, Math.Min(d[52] * 2, d.Length - 53)).TrimEnd('\0');
        var digits = new string(name.Split('.')[0].Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : -1;
    }

    // a = order, picture width, height, then x, y, zoom area for every position
    void AutofocusShoot(uint[] a)
    {
        int order = (int)a[0], count = (a.Length - 3) / 3;
        var spots = Enumerable.Range(0, count).Select(i => (x: a[3 + i * 3], y: a[4 + i * 3], area: a[5 + i * 3])).ToArray();
        try
        {
            if (order != 2)
            {
                var distance = new int[count];
                for (int i = 0; i < count; i++)
                {
                    Message = $"measuring distance ... {i + 1}/{count}   (B stops)";
                    FocusOn(spots[i].x, spots[i].y, spots[i].area);
                    distance[i] = Distance();
                }
                var sorted = Enumerable.Range(0, count).OrderBy(i => order == 0 ? -distance[i] : distance[i]);
                spots = sorted.Select(i => spots[i]).ToArray();
            }
            var before = CardObjects();
            for (int i = 0; i < count; i++)
            {
                Message = $"photo {i + 1}/{count}   (B stops)";
                Step();
                FocusOn(spots[i].x, spots[i].y, spots[i].area);
                Do(0x9207, 0xFFFFFFFF, 0);
                Shot = i + 1;
            }
            SavePreview(spots, a[1], a[2], before);
        }
        catch (InvalidDataException e) { Message = $"stopped after {Shot} photos: {e.Message}"; }
        finally { LensPosition = -1; Stacking = false; }
    }

    static readonly string[] Digits =
        { "111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
          "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111" };

    // the picture with every position numbered in the order it was shot
    void SavePreview((uint x, uint y, uint area)[] spots, uint width, uint height, HashSet<uint> before)
    {
        io.Transact(0x1016, [0xD1BD], [0, 0]); // whole frame
        Thread.Sleep(500);
        Grab();
        var image = new Image();
        if (Latest == null || image.LoadJpgFromBuffer(Latest.Jpeg) != Error.Ok) return;
        image.Convert(Image.Format.Rgb8);
        var yellow = new Color(1, 0.8f, 0);
        for (int n = 0; n < spots.Length; n++)
        {
            var at = new Vector2I((int)(spots[n].x * (long)image.GetWidth() / width), (int)(spots[n].y * (long)image.GetHeight() / height));
            image.FillRect(new Rect2I(at - new Vector2I(6, 6), new Vector2I(12, 12)), Colors.Black);
            image.FillRect(new Rect2I(at - new Vector2I(4, 4), new Vector2I(8, 8)), yellow);
            var text = (n + 1).ToString();
            image.FillRect(new Rect2I(at + new Vector2I(8, -32), new Vector2I(text.Length * 16 + 4, 24)), Colors.Black);
            for (int c = 0; c < text.Length; c++)
                for (int p = 0; p < 15; p++)
                    if (Digits[text[c] - '0'][p] == '1')
                        image.FillRect(new Rect2I(at + new Vector2I(12 + c * 16 + p % 3 * 4, -30 + p / 3 * 4), new Vector2I(4, 4)), yellow);
        }
        var numbers = CardObjects().Except(before).Select(FileNumber).Where(v => v >= 0).ToArray();
        var name = numbers.Length > 0 ? $"DSC_{numbers.Min():0000}_{numbers.Max():0000}" : $"stack_{DateTime.Now:yyyyMMdd_HHmmss}";
        var folder = ProjectSettings.GlobalizePath("user://stacks");
        System.IO.Directory.CreateDirectory(folder);
        var path = $"{folder}/{name}.jpg";
        image.SaveJpg(path, 0.92f);
        Message = $"{Shot} photos; preview saved to {path}";
    }
}
