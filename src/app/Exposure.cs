using Godot;
using System;
using System.Linq;

// Exposure lock and exposure bracketing
public partial class Main
{
    bool bracketing;
    double? brightest, darkest; // exposure levels in stops
    int brightMode;

    uint Value(ushort code) => cam.Props.TryGetValue(code, out var p) ? p.Current : 0;
    bool ManualMode => Value(0x500E) == 1;
    // M brackets with the shutter, the auto modes with exposure compensation
    ushort BracketProp => ManualMode ? (ushort)0xD100 : (ushort)0x5010;
    double Level(uint v) => ManualMode ? Math.Log2((v >> 16) / (double)(v & 0xFFFF)) : (short)v / 1000.0;

    void ToggleLock()
    {
        if (cam.Status == "") cam.Commands.Enqueue(("lock", []));
    }

    void SetBracketEnd(bool bright)
    {
        if (brightMode != (int)Value(0x500E)) brightest = darkest = null;
        brightMode = (int)Value(0x500E);
        if (bright) brightest = Level(Value(BracketProp));
        else darkest = Level(Value(BracketProp));
    }

    string EndText(bool bright) => (bright ? brightest : darkest) is { } v
        ? (brightMode == 1 ? $"{Math.Pow(2, v):0.####} s" : $"{v:+0.0;-0.0;0} EV") : "set";

    // null when ready, otherwise why not
    string BracketProblem()
    {
        if (ManualMode && Value(0xD054) == 1) return "turn auto ISO off";
        if (side.Get("bracketMode", 0) == 1 && (brightest == null || darkest == null || brightMode != (int)Value(0x500E)))
            return "set both ends";
        return null;
    }

    void StartBracket()
    {
        var prop = BracketProp;
        if (cam.Status != "" || !cam.Props.TryGetValue(prop, out var p)) return;
        var choices = ManualMode ? p.Values.Where(v => v < 0xFFFFFFFD && (v & 0xFFFF) != 0 && v >> 16 != 0).ToArray() : p.Values;
        if (choices.Length == 0) return;
        double from, to;
        int count;
        if (side.Get("bracketMode", 0) == 0)
        {
            // +/- range around the current exposure
            double now = Level(p.Current), range = side.Get("bracketRange", 2);
            (from, to, count) = (now + range, now - range, side.Get("bracketShots", 3));
        }
        else (from, to, count) = (brightest.Value, darkest.Value, side.Get("bracketSteps", 1) + 2);

        var args = new System.Collections.Generic.List<uint> { prop, (uint)p.Size, p.Current };
        for (int i = 0; i < count; i++)
        {
            double level = from + (to - from) * i / (count - 1);
            args.Add(choices.MinBy(v => Math.Abs(Level(v) - level)));
        }
        side.Toggle();
        cam.Moved = cam.Shot = 0;
        cam.CancelStack = cam.StackFailed = false;
        cam.Stacking = stacking = bracketing = true;
        cam.Commands.Enqueue(("bracket", args.ToArray()));
    }
}
