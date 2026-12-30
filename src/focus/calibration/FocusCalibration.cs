using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;

// Focus calibration: saved per camera model and lens, with a default per camera model
public partial class Camera
{
    public volatile string Model = "unknown camera", LensName = "unknown lens";
    string calibrationFor; // camera and lens the current values were loaded for

    static string Safe(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || " .-_()".Contains(c) ? c : '_')).Trim();
    static string Folder(string model) => ProjectSettings.GlobalizePath($"user://calibrations/focus/{Safe(model)}");
    static string LensFolder(string model, string lens) => $"{Folder(model)}/lens/{Safe(lens)}";
    public static string DefaultFile(string model) => $"{Folder(model)}/default.cfg";

    // v1-short, v1-full, v1-fullest, or v1-manual-<name>
    public static string CalibrationFile(string model, string lens, string kind, string name = null) =>
        $"{LensFolder(model, lens)}/v1-{kind}{(name == null ? "" : "-" + Safe(name))}.cfg";

    // what older versions saved, one file per lens
    string OldFile => oldLensName == null ? null : $"{Folder(Model)}/lens/{Safe(oldLensName)}.cfg";
    string oldLensName;

    static string Newest(string folder, Func<string, bool> wanted) => !Directory.Exists(folder) ? null
        : Directory.GetFiles(folder, "v1-*.cfg").Where(f => wanted(Path.GetFileName(f)))
            .MaxBy(File.GetLastWriteTimeUtc);

    // the last automatic calibration of this lens, empty if there is none
    SpeedCal[] Previous()
    {
        var file = Newest(LensFolder(Model, LensName), name => !name.StartsWith("v1-manual-"));
        if (file == null && File.Exists(OldFile)) file = OldFile;
        var config = new ConfigFile();
        return file != null && config.Load(file) == Error.Ok ? Read(config) : [];
    }

    static SpeedCal[] Read(ConfigFile config) => config.GetSections()
        .Where(section => StepOf(section) > 0 && config.HasSectionKey(section, "walk"))
        .Select(section =>
        {
            var tested = config.HasSectionKey(section, "tested") ? config.GetValue(section, "tested").AsInt32Array() : Pauses;
            return new SpeedCal(StepOf(section),
                config.GetValue(section, "move_ms", 110.0).AsDouble(), tested,
                config.GetValue(section, "walk").AsString().PadRight(tested.Length, 'F').Take(tested.Length)
                    .Select(c => c == 'P' ? Grade.Pass : c == 'W' ? Grade.Warn : Grade.Fail).ToArray(),
                config.GetValue(section, "backlash", 0).AsInt32());
        }).ToArray();

    // the slow speed keeps the section older files have
    static string Section(int step) => step == MeasureStep ? "focus" : $"focus_{step}";
    static int StepOf(string section) => section == "focus" ? MeasureStep
        : section.StartsWith("focus_") && int.TryParse(section["focus_".Length..], out var step) ? step : 0;

    // the worse of the walks from either end, one letter per pause
    static string WalkGrades(SpeedResults speed) => string.Concat(Enumerable.Range(0, Pauses.Length).Select(i =>
    {
        Grade near = speed.Rows[2].Grades[i], far = speed.Rows[3].Grades[i];
        return near == Grade.Pass && far == Grade.Pass ? 'P'
            : near is Grade.Pass or Grade.Warn && far is Grade.Pass or Grade.Warn ? 'W' : 'F';
    }));

    // tested at all? (a lens can be too short for a speed)
    public static bool Walked(SpeedResults speed) => speed.WalkMoves > 0;

    // tried by a manual calibration at all, even if the lens broke off every walk
    public static bool Tried(SpeedResults speed) =>
        speed.Rows.Skip(2).Any(row => row.Grades[0] is Grade.Pass or Grade.Warn or Grade.Fail);

    // one section per speed. Automatic: the walk grades, and the pause if every timing test
    // had one passing. Manual: the grade of the walks at the one pause, whatever it is
    public void SaveCalibration(string file, TestResults results)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var config = new ConfigFile();
        bool manual = results.Kind == "manual";
        foreach (var speed in results.Speeds.Where(manual ? Tried : Walked))
        {
            var section = Section(speed.Step);
            if (manual)
            {
                var walks = speed.Rows.Skip(2).Select(row => row.Grades[0]).ToList();
                config.SetValue(section, "walk", walks.All(g => g == Grade.Pass) ? "P"
                    : walks.All(g => g is Grade.Pass or Grade.Warn) ? "W" : "F");
                config.SetValue(section, "tested", new[] { speed.Pause.Value });
            }
            else config.SetValue(section, "walk", WalkGrades(speed));
            config.SetValue(section, "move_ms", speed.MoveMs);
            config.SetValue(section, "backlash", speed.Backlash);
            if (speed.Pause is int pause) config.SetValue(section, "pause_ms", pause); // -1 = no pause
        }
        var error = config.Save(file);
        if (error != Error.Ok) throw new IOException($"could not save: {error}");
        Commands.Enqueue(("reload_calibration", []));
    }

    // on the camera thread: follows lens changes
    void LoadCalibration()
    {
        LensName = ReadLens();
        var key = $"{Model}|{LensName}";
        if (key == calibrationFor) return;
        calibrationFor = key;
        var config = new ConfigFile();
        var file = ResolveProfile();
        bool found = file != null && config.Load(file) == Error.Ok;
        ActiveProfile = found ? file : null;
        pauseAfterMove = found ? config.GetValue("focus", "pause_ms", SettlePause).AsInt32() : SettlePause;
        Backlash = found ? config.GetValue("focus", "backlash", 0).AsInt32() : 0;
        Calibration = found ? WithSteps(Read(config)) : [];
    }

    // there is no lens name property, so it is put together from what the lens reports
    string ReadLens()
    {
        uint Value(ushort prop) => ReadProp(prop)?.Current ?? 0;
        uint from = Value(0xD0E3), to = Value(0xD0E4), wide = Value(0xD0E5), tele = Value(0xD0E6);
        oldLensName = null;
        if (from == 0) return "unknown lens";
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var length = from == to ? (from / 100.0).ToString(c) : $"{(from / 100.0).ToString(c)}-{(to / 100.0).ToString(c)}";
        var stop = wide == tele ? (wide / 100.0).ToString(c) : $"{(wide / 100.0).ToString(c)}-{(tele / 100.0).ToString(c)}";
        uint id = Value(0xD0E0);
        oldLensName = $"{length}mm f{stop} (id {id})";
        // manufacturer, focal length, max aperture, model id; the camera names no manufacturer
        return $"unknown_{length}mm_f{stop}_id{id}";
    }

    // model name from the PTP DeviceInfo set
    void ReadModel()
    {
        var (rc, d) = io.Transact(0x1001, []);
        if (rc != 0x2001) return;
        try
        {
            int at = 8;
            string Text()
            {
                int chars = d[at++];
                var text = Encoding.Unicode.GetString(d, at, chars * 2).TrimEnd('\0');
                at += chars * 2;
                return text;
            }
            Text(); // vendor extension description
            at += 2; // functional mode
            for (int i = 0; i < 5; i++) at += 4 + 2 * (int)BitConverter.ToUInt32(d, at);
            Text(); // manufacturer
            var model = Text();
            if (model != "") Model = model;
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException) { }
    }
}
