using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Godot;

// Focus position reliability test: the same moves counted several times, every one logged.
// No backlash compensation here, this is meant to show what the lens really does.
public partial class Camera
{
    const int Rounds = 5, Sweeps = 3;
    // ways of sweeping the whole range: move size, and pause after each move in ms
    static readonly (int size, int pause, string name)[] Ways =
        [(MeasureStep, 0, "40 steps"), (MeasureStep, 200, "40 steps + pause"), (200, 0, "200 steps")];
    public volatile string Report; // summary of the last test
    List<string> trace; // one line per lens move while testing, else null
    string phase = "";

    void ReliabilityTest()
    {
        trace = new() { "phase,steps,response,milliseconds,busy_polls,false_end" };
        List<int> near = new(), far = new(), sum = new();
        var ranges = Ways.Select(_ => (outward: new List<int>(), inward: new List<int>())).ToArray();
        var stopped = "";
        Report = null;
        try
        {
            LensPosition = -1;
            // the chosen point: count to each limit, coming back after each count
            for (int round = 1; round <= Rounds; round++)
            {
                Message = $"testing the point ... {round}/{Rounds}   (B stops)";
                int toNear = Count(-1, $"{round} point to near");
                near.Add(toNear);
                Return(toNear, 1, $"{round} back from near");
                int toFar = Count(1, $"{round} point to far");
                far.Add(toFar);
                sum.Add(toNear + toFar);
                Return(toFar, -1, $"{round} back from far");
            }
            // the whole focus range, both ways, moving in different ways
            phase = "go to near limit";
            Home();
            for (int w = 0; w < Ways.Length; w++)
                for (int round = 1; round <= Sweeps; round++)
                {
                    var (size, pause, name) = Ways[w];
                    Message = $"testing the range, {name} ... {round}/{Sweeps}   (B stops)";
                    ranges[w].outward.Add(Count(1, $"{round} {name} near to far", size, pause));
                    ranges[w].inward.Add(Count(-1, $"{round} {name} far to near", size, pause));
                }
            LensPosition = 0;
        }
        catch (InvalidDataException e) { stopped = e.Message; }
        finally
        {
            var lines = new List<string> { Line("Point to near", near), Line("Point to far", far), Line("Sum", sum) };
            for (int w = 0; w < Ways.Length; w++)
            {
                lines.Add(Line($"{Ways[w].name}, near to far", ranges[w].outward));
                lines.Add(Line($"{Ways[w].name}, far to near", ranges[w].inward));
            }
            lines.Add($"False end replies handled: {trace.Count(l => l.EndsWith(",1"))}");
            Report = Save(stopped, lines);
            trace = null;
            Stacking = false;
        }
    }

    // steps to a limit, counted the same way as when measuring a position
    int Count(int direction, string name, int size = MeasureStep, int pause = 0)
    {
        phase = name;
        int steps = 0;
        while (true)
        {
            Step();
            if (!Drive(direction * size)) return steps;
            if ((steps += size) > 80_000) throw new InvalidDataException("lens did not report its limit");
            Thread.Sleep(pause);
        }
    }

    // Back to where a count started. The count leaves out the last, partial move,
    // so add half a move: that also keeps the next count away from a rounding edge.
    void Return(int counted, int direction, string name)
    {
        phase = name;
        for (int left = counted + MeasureStep / 2; left > 0; left -= MeasureStep)
        {
            Step();
            if (!Drive(direction * Math.Min(MeasureStep, left))) return; // shows up in the log
        }
    }

    static string Line(string name, List<int> v) =>
        v.Count == 0 ? $"{name}: -" : $"{name}: {string.Join("  ", v)}   (spread {v.Max() - v.Min()})";

    string Save(string stopped, List<string> lines)
    {
        var text = string.Join("\n", lines);
        if (stopped != "") text = $"Stopped: {stopped}\n{text}";
        try
        {
            var folder = ProjectSettings.GlobalizePath("user://tests");
            Directory.CreateDirectory(folder);
            var path = $"{folder}/focus_{DateTime.Now:yyyyMMdd_HHmmss}";
            File.WriteAllText(path + ".txt", text + "\n");
            File.WriteAllLines(path + ".csv", trace);
            text += $"\nLog: {path}.csv";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text += $"\nLog not saved: {e.Message}"; }
        return text;
    }
}
