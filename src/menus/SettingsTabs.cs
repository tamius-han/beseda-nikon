using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// The tabs that are about the app, not the camera: their values live in ui.cfg
public partial class SettingsMenu
{
    public SideMenu App; // keeps ui.cfg and the bindings
    string listening;    // action waiting for a new button or key
    bool listeningKeys;
    ulong listenFrom;

    Row Setting(string name, string key, int fallback, int[] values, Func<int, string> text = null, bool clamp = true) =>
        new(name, 0)
        {
            Clamp = clamp,
            Local = () =>
            {
                int now = App.Get(key, fallback);
                return new(values.Select(v => text?.Invoke(v) ?? $"{v}").ToArray(),
                    Array.IndexOf(values, values.MinBy(v => Math.Abs(v - now))), i => App.Store(key, values[i]));
            }
        };

    Row Named(string name, string key, int fallback, IReadOnlyList<string> names) =>
        Setting(name, key, fallback, Enumerable.Range(0, names.Count).ToArray(), i => names[i], false);

    Row Flag(string name, string key, int fallback) => Named(name, key, fallback, ["Off", "On"]);

    static int[] Span(int from, int to, int step = 1) => Enumerable.Range(0, (to - from) / step + 1).Select(i => from + i * step).ToArray();
    static Row Header(string name) => new(name, 0) { IsHeader = true };

    IEnumerable<Row> DisplayRows()
    {
        yield return Header("Display");
        yield return Flag("Info overlay", "info", 1);
        yield return Named("Overlay position", "overlayTop", 0, ["Bottom", "Top"]);
        // until changed, the padding follows half the font size
        yield return Setting("Overlay padding", "overlayPad", App.Get("overlaySize", 32) / 2, Span(0, 200, 2));
        yield return Main.Shrink < 1 ? Setting("Overlay text", "overlaySizeDesktop", 16, Span(10, 48, 2))
            : Setting("Overlay text", "overlaySize", 32, Span(16, 64, 2));
        // desktop mode has its own size, shown as it appears on screen
        yield return Main.Shrink < 1 ? Setting("Menu text", "menuSizeDesktop", 16, Span(10, 48, 2))
            : Setting("Menu text", "menuSize", 26, Span(10, 48, 2));
        yield return Named("Histogram position", "histogramCorner", 0, ["Bottom right", "Bottom left", "Top right", "Top left"]);
        yield return new Row("Log camera values", 0) { Run = () => App.Dump?.Invoke() };

        yield return Header("Zebras");
        Func<int, string> percent = v => $"{v}%";
        yield return Setting("Highlights", "zebraHi", 95, [70, 75, 80, 85, 90, 95, 97, 99, 100], percent);
        yield return Setting("Shadows", "zebraLo", 5, [0, 1, 3, 5, 10, 15, 20, 25, 30], percent);

        yield return Header("Composition guides");
        yield return Setting("Guide line thickness", "lineWidth", 1, Span(1, 8));

        yield return Header("Safe zones (all)");
        int line = App.Get("lineWidth", 1); // what zones were drawn with before they had their own
        yield return Setting("Safe zone outline thickness", "zoneOutline", line, Span(1, 8));
        yield return Named("Safe zone alignment", "zoneAlign", 0, GuideOverlay.Alignments);
        yield return Flag("Show guides", "zoneGuides", 0);
        yield return Setting("Safe zone guide line thickness", "zoneGuideLine", line, Span(1, 8));
        yield return Setting("Guide opacity", "zoneOpacity", 50, Span(10, 100, 10), percent);

        foreach (var zone in GuideOverlay.Zones)
        {
            string key = "zone" + zone.Name;
            yield return Header($"Safe zone {zone.Name}");
            yield return Flag("Show", key, 0);
            yield return Flag("Show in menu", key + "InMenu", 1);
            if (zone.Long == 0)
            {
                yield return Setting("Ratio width", "zoneWidth", 7, Span(1, 100));
                yield return Setting("Ratio height", "zoneHeight", 3, Span(1, 100));
            }
            yield return Named("Colour", key + "Colour", zone.Colour, GuideOverlay.Palette.Select(c => c.Name).ToArray());
        }
    }

    IEnumerable<Row> ProgramRows()
    {
        yield return Header("Window");
        yield return Named("Launch in full screen", "fullscreen", 2, ["Yes", "No", "Autodetect"]);
        yield return Named("Use desktop mode", "desktop", 2, ["No", "Yes", "Autodetect"]);
        yield return Header("Mouse and touch");
        yield return Named("Click/touch to focus", "clickFocus", 0, ["Yes", "No"]);
    }

    IEnumerable<Row> ControlRows()
    {
        foreach (bool keys in new[] { false, true })
        {
            yield return Header(keys ? "Keyboard" : "Controller");
            var map = keys ? App.Binds.Keys : App.Binds.Pad;
            foreach (var action in map.Keys.ToList())
                yield return new Row(action, 0)
                {
                    Show = () => listening == action && listeningKeys == keys ? "press..."
                        : keys ? OS.GetKeycodeString((Key)map[action]) : Bindings.PadName(map[action]),
                    Run = () => (listening, listeningKeys, listenFrom) = (action, keys, Time.GetTicksMsec())
                };
        }
    }

    // true while a new binding is being waited for: the event is not a command then
    bool Capture(InputEvent e)
    {
        if (listening == null) return false;
        ulong waited = Time.GetTicksMsec() - listenFrom;
        if (waited > 5000) { listening = null; return false; }
        int code = listeningKeys ? Bindings.KeyCode(e) : binds.PadCode(e);
        if (code >= 0 && waited > 300) // not a second copy of the press that asked
        {
            App.Rebind(listeningKeys, listening, code);
            listening = null;
            Refresh();
        }
        return true;
    }
}
