using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

public record Profile(string Path, string Label);

// Which calibration file is used. The user's own are under user://, the ones that come
// with the app under res://lens-calibrations, both as <camera>/lens/<lens>/v1-*.cfg
public partial class Camera
{
    const string BuiltIn = "res://lens-calibrations";
    static string UserRoot => ProjectSettings.GlobalizePath("user://calibrations/focus");
    static string SelectionFile => $"{UserRoot}/selected.cfg";
    public volatile string ActiveProfile; // the file in use, null = none

    // folder names are compared without case and spaces
    static string Loose(string name) => name.Replace(" ", "").ToLowerInvariant();
    // and lenses without the manufacturer, which the camera does not report
    static string LensKey(string name) => Loose(name[(name.IndexOf('_') + 1)..]);

    static IEnumerable<string> Folders(string path) =>
        DirAccess.DirExistsAbsolute(path) ? DirAccess.GetDirectoriesAt(path) : [];

    static IEnumerable<string> ConfigsIn(string path) => DirAccess.DirExistsAbsolute(path)
        ? DirAccess.GetFilesAt(path).Where(f => f.EndsWith(".cfg")).Select(f => $"{path}/{f}") : [];

    // every folder under a root that belongs to this camera and lens
    static IEnumerable<string> LensFolders(string root, string model, string lens) =>
        Folders(root).Where(m => Loose(m) == Loose(Safe(model)))
            .SelectMany(m => Folders($"{root}/{m}/lens").Where(l => LensKey(l) == LensKey(Safe(lens)))
                .Select(l => $"{root}/{m}/lens/{l}"));

    public static string ProfileName(string path)
    {
        if (path == null) return "none";
        var name = Path.GetFileNameWithoutExtension(path);
        if (path.StartsWith(BuiltIn)) return name == "v1-default" ? "Built-in default" : $"Built-in {name}";
        if (name == "default") return "My camera default";
        if (name.StartsWith("v1-manual-")) return name["v1-manual-".Length..];
        return name switch
        {
            "v1-short" => "Short calibration", "v1-full" => "Full calibration", "v1-fullest" => "Fullest calibration",
            _ => "Older calibration"
        };
    }

    // the user's, newest first
    static IEnumerable<string> UserProfiles(string model, string lens) =>
        LensFolders(UserRoot, model, lens).SelectMany(ConfigsIn)
            .Where(f => Path.GetFileName(f).StartsWith("v1-")).OrderByDescending(File.GetLastWriteTimeUtc);

    public static List<Profile> LensProfiles(string model, string lens) =>
        UserProfiles(model, lens).Concat(LensFolders(BuiltIn, model, lens).SelectMany(ConfigsIn)
            .Where(f => Path.GetFileName(f).StartsWith("v1-")))
            .Select(f => new Profile(f, ProfileName(f))).ToList();

    // everything to choose from for what is on the camera now
    public List<Profile> CurrentProfiles()
    {
        var found = LensProfiles(Model, LensName);
        foreach (var file in new[] { OldFile, DefaultFile(Model) })
            if (file != null && File.Exists(file)) found.Add(new(file, ProfileName(file)));
        return found;
    }

    static IEnumerable<string> ModelFolders(string model) => new[] { UserRoot, BuiltIn }
        .SelectMany(root => Folders(root).Where(m => Loose(m) == Loose(model)).Select(m => $"{root}/{m}/lens"));

    // cameras and lenses there is at least one profile for
    public static List<string> ProfileCameras() => new[] { UserRoot, BuiltIn }.SelectMany(Folders)
        .DistinctBy(Loose).Where(m => ProfileLenses(m).Count > 0).Order().ToList();

    public static List<string> ProfileLenses(string model) => ModelFolders(model)
        .SelectMany(lenses => Folders(lenses).Where(l => ConfigsIn($"{lenses}/{l}").Any(f => Path.GetFileName(f).StartsWith("v1-"))))
        .DistinctBy(LensKey).OrderBy(LensKey, StringComparer.Ordinal).ToList();

    public string SelectedProfile()
    {
        var config = new ConfigFile();
        if (!File.Exists(SelectionFile) || config.Load(SelectionFile) != Error.Ok) return null;
        var file = config.GetValue("selected", $"{Model}|{LensName}", "").AsString();
        return file != "" && Godot.FileAccess.FileExists(file) ? file : null;
    }

    // remembered for this camera and lens, unless told of others
    public void SelectProfile(string file, string model = null, string lens = null)
    {
        var config = new ConfigFile();
        if (File.Exists(SelectionFile)) config.Load(SelectionFile);
        config.SetValue("selected", $"{model ?? Model}|{lens ?? LensName}", file);
        Directory.CreateDirectory(UserRoot);
        var error = config.Save(SelectionFile);
        if (error != Error.Ok) { Message = $"could not remember the profile: {error}"; return; }
        if ((model ?? Model) == Model && (lens ?? LensName) == LensName) ActiveProfile = file;
        Commands.Enqueue(("reload_calibration", []));
    }

    // the profile picked last, else the user's newest calibration, else the one that comes
    // with the app, else the user's default for the camera, else none
    string ResolveProfile() =>
        SelectedProfile()
        ?? UserProfiles(Model, LensName).FirstOrDefault()
        ?? (File.Exists(OldFile) ? OldFile : null)
        ?? LensFolders(BuiltIn, Model, LensName).Select(folder => $"{folder}/v1-default.cfg")
            .FirstOrDefault(Godot.FileAccess.FileExists)
        ?? (File.Exists(DefaultFile(Model)) ? DefaultFile(Model) : null);
}
