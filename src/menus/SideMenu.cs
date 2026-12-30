using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class SideMenu : HBoxContainer
{
    record Item(string Name, Func<string> Value, Action<int> Change)
    {
        public bool Disabled { get; init; } // greyed out
        public Func<Color> Tint { get; init; } // colour of the value
        public Func<Choices> Values { get; init; } // set when there is a list to pick from
    }
    public Bindings Binds;
    public Camera Cam; // for the lens profiles
    public readonly ConfigFile Config = new();
    public Action Dump, Changed, OpenGallery, SetPositions, Generate, Shoot, Play, Bracket;
    public Action<int, bool> TestFocus; // repetitions, try every pause
    public Action StepTest;
    public Action<int[]> ManualTest;    // pause after each move for every speed, fastest first
    public Action<bool> SetBracketEnd;
    public Action<Action> ConfirmManual; // warns, then runs the action if accepted
    public Func<bool, string> EndText;
    public Func<string> BracketProblem;
    public Func<int> MarkCount;
    public Func<bool> MarksValid; // saved since the last autofocus
    record Page(string Name, PanelContainer Panel, VBoxContainer List, List<Item> Items)
    {
        public int Row;
    }
    readonly List<Page> pages = new();
    PanelContainer panelTemplate;
    [Export] public StyleBox Normal, Selected; // same look as the shooting menu
    string listening;
    double wait, timeout;

    public bool Listening => listening != null;
    ValuePicker picker;

    // rows that only do something: A (or a click) runs them, pressing right does not
    static readonly HashSet<string> Actions = new()
        { "Set positions", "Generate focus stack", "Shoot all positions", "Play", "Shoot", "Brightest", "Darkest", "Log camera values", "Gallery",
          "Short", "Full", "Fullest" };
    bool IsAction(Page page) => page.Name is "Controller" or "Keyboard" || Actions.Contains(page.Items[page.Row].Name);

    public override void _Ready()
    {
        panelTemplate = GetNode<PanelContainer>("%PanelTemplate");
        panelTemplate.Hide();
        picker = ValuePicker.Create(this, panelTemplate.GetThemeStylebox("panel"), Normal, Selected);
        Config.Load("user://ui.cfg");
        Hide();
    }

    public void Load(Bindings binds)
    {
        Binds = binds;
        // written out so it can be found and edited; no menu entry yet
        if (!Config.HasSectionKey("gallery", "save_dir"))
        {
            Config.SetValue("gallery", "save_dir", "");
            Config.Save("user://ui.cfg");
        }
        // Bindings saved while the gallery had its own button: the menu takes that
        // button back, and the menu's old one quits
        if (Config.HasSectionKey("pad", "gallery"))
        {
            var menuButton = Config.GetValue("pad", "gallery", 4);
            Config.SetValue("pad", "quit", Config.GetValue("pad", "side", 6));
            Config.SetValue("pad", "side", menuButton);
            Config.EraseSectionKey("pad", "gallery");
            Config.Save("user://ui.cfg");
        }
        foreach (var (section, map) in new[] { ("pad", binds.Pad), ("keys", binds.Keys) })
            foreach (var a in new List<string>(map.Keys))
                map[a] = Config.GetValue(section, a, map[a]).AsInt32();
    }

    public int Get(string key, int fallback) => Config.GetValue("ui", key, fallback).AsInt32();

    public void SetWidth(float width)
    {
        panelTemplate.CustomMinimumSize = new Vector2(width, 0);
        foreach (var page in pages)
        {
            page.Panel.CustomMinimumSize = panelTemplate.CustomMinimumSize;
            page.Panel.ResetSize();
        }
        ResetSize();
    }

    void BracketPage(List<Item> items)
    {
        bool two = Get("bracketMode", 0) == 1;
        items.Add(new("Mode", () => Arrows(two ? "Two exposures" : "+/- range"), d => { Set("ui", "bracketMode", two ? 0 : 1); Rebuild(); }));
        if (two)
        {
            items.Add(new("Brightest", () => EndText(true), d => { if (d > 0) SetBracketEnd(true); }));
            items.Add(new("Darkest", () => EndText(false), d => { if (d > 0) SetBracketEnd(false); }));
            items.Add(Number("Steps between", "bracketSteps", 1, 1, 0, 15));
        }
        else
        {
            items.Add(Number("Range +/- EV", "bracketRange", 2, 1, 1, 5));
            items.Add(Number("Shots", "bracketShots", 3, 2, 3, 15));
        }
        items.Add(new("Shoot", () => BracketProblem() ?? "", d => { if (d > 0 && BracketProblem() == null) Bracket(); }));
    }

    // the mode decides which rows the page has
    void Rebuild()
    {
        Close();
        Open("Multiple exposure");
    }

    public void Store(string key, int value) => Set("ui", key, value);

    void Set(string section, string key, int value)
    {
        Config.SetValue(section, key, value);
        Config.Save("user://ui.cfg");
        Changed?.Invoke();
    }

    public void Toggle()
    {
        Visible = !Visible;
        listening = null;
        picker.Close();
        while (pages.Count > 0) Close();
        if (Visible) Open("Menu");
    }

    public bool InAutomation => Visible && pages.Exists(p => p.Name == "Focus automation");

    public void ShowAutomation() => ShowPage("Focus automation");

    // reopen the menu on one of the main page's entries
    public void ShowPage(string name)
    {
        if (Visible) Toggle();
        Toggle();
        pages[0].Row = pages[0].Items.FindIndex(i => i.Name == name);
        Open(name);
    }

    public void Back()
    {
        if (picker.IsOpen) picker.Close();
        else if (pages.Count <= 1) Toggle();
        else Close();
    }

    void Close()
    {
        picker.Close();
        var page = pages[^1];
        pages.RemoveAt(pages.Count - 1);
        RemoveChild(page.Panel);
        page.Panel.QueueFree();
    }

    static string Arrows(string v) => $"<  {v}  >";
    Item Link(string name) => new(name, () => ">", d => { if (d > 0) Open(name); });

    Item Choice(string name, string key, int fallback, string off, string on) =>
        new(name, () => Arrows(Get(key, fallback) == 1 ? on : off), d => Set("ui", key, 1 - Get(key, fallback)));

    Item Flag(string name, string key, int fallback) => Choice(name, key, fallback, "Off", "On");

    Item Number(string name, string key, int fallback, int step, int min, int max) =>
        new(name, () => Arrows($"{Get(key, fallback)}"), d => Set("ui", key, Math.Clamp(Get(key, fallback) + d * step, min, max)))
            { Values = () => Numbers(key, Get(key, fallback), Enumerable.Range(0, (max - min) / step + 1).Select(i => min + i * step).ToArray()) };

    // numbers to pick from, the nearest one marked
    Choices Numbers(string key, int now, int[] values, string unit = "") => new(
        values.Select(v => $"{v}{unit}").ToArray(),
        Array.IndexOf(values, values.MinBy(v => Math.Abs(v - now))),
        i => Set("ui", key, values[i]));

    // names to pick from, stored by their place in the list
    Choices Named(string key, int now, IEnumerable<string> names) =>
        new(names.ToArray(), now, i => Set("ui", key, i));

    // one of a fixed list of percentages
    Item Steps(string name, string key, int fallback, int[] values, string unit = "%") =>
        new(name, () => Arrows($"{Get(key, fallback)}{unit}"), d =>
        {
            int at = Array.FindIndex(values, v => v >= Get(key, fallback));
            if (at < 0) at = values.Length - 1;
            Set("ui", key, values[Math.Clamp(at + d, 0, values.Length - 1)]);
        }) { Values = () => Numbers(key, Get(key, fallback), values, unit) };

    int Colour(GuideOverlay.Zone zone) =>
        Math.Clamp(Get("zone" + zone.Name + "Colour", zone.Colour), 0, GuideOverlay.Palette.Length - 1);

    void ZonePage(List<Item> items, GuideOverlay.Zone zone)
    {
        string key = "zone" + zone.Name;
        items.Add(Flag("Show", key, 0));
        if (zone.Long == 0)
        {
            items.Add(Number("Ratio width", "zoneWidth", 7, 1, 1, 100));
            items.Add(Number("Ratio height", "zoneHeight", 3, 1, 1, 100));
        }
        items.Add(new("Colour", () => Arrows(GuideOverlay.Palette[Colour(zone)].Name),
            d => Set("ui", key + "Colour", Mathf.PosMod(Colour(zone) + d, GuideOverlay.Palette.Length)))
            {
                Tint = () => GuideOverlay.Palette[Colour(zone)].Colour,
                Values = () => Named(key + "Colour", Colour(zone), GuideOverlay.Palette.Select(c => c.Name))
            });

        // the choices depend on the selected guide
        System.Collections.Generic.List<Vector2> Places() => GuideOverlay.Positions(Get("guide", 0), PictureSize());
        int At() => Math.Clamp(Get(key + "At", 0), 0, Places().Count - 1);
        string Where(int i)
        {
            var p = Places()[i];
            return i == 0 ? "Centre" : $"{Mathf.RoundToInt(p.X * 100)}% , {Mathf.RoundToInt(p.Y * 100)}%";
        }
        items.Add(new("Position", () => Arrows(Where(At())), d => Set("ui", key + "At", Mathf.PosMod(At() + d, Places().Count)))
            { Values = () => Named(key + "At", At(), Enumerable.Range(0, Places().Count).Select(Where)) });
        items.Add(Flag("Show guide", key + "Guide", 0));
        items.Add(Steps("Guide opacity", key + "Opacity", 50, new[] { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 }));
    }

    public Func<Vector2> PictureSize; // of the live view on screen

    void Open(string page)
    {
        var items = new List<Item>();
        if (page == "Menu")
        {
            items.Add(Flag("Histogram", "histogram", 0));
            foreach (var p in new[] { "UI display", "Controls", "Overlays", "Multiple exposure", "Focus automation" }) items.Add(Link(p));
            items.Add(new("Gallery", () => "", d => { if (d > 0) OpenGallery?.Invoke(); }));
        }
        else if (page == "Overlays")
        {
            items.Add(Link("Zebras"));
            items.Add(Flag("Clipping", "clipping", 0));
            int Guide() => Math.Clamp(Get("guide", 0), 0, GuideOverlay.Guides.Length - 1);
            items.Add(new("Guides", () => Arrows(GuideOverlay.Guides[Guide()]),
                d => Set("ui", "guide", Mathf.PosMod(Guide() + d, GuideOverlay.Guides.Length)))
                { Values = () => Named("guide", Guide(), GuideOverlay.Guides) });
            items.Add(Link("Safe zones"));
            items.Add(Number("Line thickness", "lineWidth", 1, 1, 1, 8));
        }
        else if (page == "Safe zones")
        {
            foreach (var zone in GuideOverlay.Zones)
            {
                string name = zone.Name, key = "zone" + name;
                items.Add(new(name, () => Get(key, 0) == 1 ? "On  >" : ">", d => { if (d > 0) Open(name); })
                    { Tint = () => Get(key, 0) == 1 ? GuideOverlay.Palette[Colour(zone)].Colour : Colors.White });
            }
        }
        else if (Array.Find(GuideOverlay.Zones, z => z.Name == page) is { } chosen) ZonePage(items, chosen);
        else if (page == "Zebras")
        {
            items.Add(Flag("Zebras", "zebraOn", 0));
            items.Add(Steps("Highlights", "zebraHi", 95, new[] { 70, 75, 80, 85, 90, 95, 97, 99, 100 }));
            items.Add(Steps("Shadows", "zebraLo", 5, new[] { 0, 1, 3, 5, 10, 15, 20, 25, 30 }));
        }
        else if (page == "UI display")
        {
            items.Add(Flag("Info overlay", "info", 1));
            items.Add(Choice("Overlay position", "overlayTop", 0, "Bottom", "Top"));
            // until changed, the padding follows half the font size
            int Half() => Get("overlaySize", 32) / 2;
            items.Add(new("Overlay padding", () => Arrows($"{Get("overlayPad", Half())}"),
                d => Set("ui", "overlayPad", Math.Clamp(Get("overlayPad", Half()) + d * 2, 0, 200)))
                { Values = () => Numbers("overlayPad", Get("overlayPad", Half()), Enumerable.Range(0, 101).Select(i => i * 2).ToArray()) });
            items.Add(Number("Overlay text", "overlaySize", 32, 2, 16, 64));
            items.Add(Number("Menu text", "menuSize", 26, 2, 16, 48));
            string[] corners = { "Bottom right", "Bottom left", "Top right", "Top left" };
            items.Add(new("Histogram position", () => Arrows(corners[Get("histogramCorner", 0)]),
                d => Set("ui", "histogramCorner", Mathf.PosMod(Get("histogramCorner", 0) + d, 4)))
                { Values = () => Named("histogramCorner", Get("histogramCorner", 0), corners) });
            items.Add(new("Log camera values", () => "", d => { if (d > 0) Dump?.Invoke(); }));
        }
        else if (page == "Controls") { items.Add(Link("Controller")); items.Add(Link("Keyboard")); }
        else if (page is "Controller" or "Keyboard")
        {
            var map = page == "Controller" ? Binds.Pad : Binds.Keys;
            foreach (var a in map.Keys)
                items.Add(new(a, () => listening == a ? "press..." : map == Binds.Pad ? Bindings.PadName(map[a]) : OS.GetKeycodeString((Key)map[a]),
                    d => { if (d > 0) { listening = a; timeout = 5; } }));
        }
        else if (page == "Focus automation")
        {
            items.Add(new("Set positions", () => "", d => { if (d > 0) SetPositions?.Invoke(); }));
            bool manual = Get("focusMode", 0) == 1;
            items.Add(new("Focus mode", () => Arrows(Get("focusMode", 0) == 1 ? "Manual" : "AF"),
                d =>
                {
                    void Switch() { Set("ui", "focusMode", 1 - Get("focusMode", 0)); Close(); Open("Focus automation"); }
                    if (manual) Switch();
                    else ConfirmManual(Switch);
                }));
            items.Add(Link("Lens profile"));
            items.Add(Link("Calibration"));
            if (manual && MarkCount() == 2)
            {
                items.Add(Number("Positions between", "stackCount", 5, 1, 1, 50));
                items.Add(new("Generate focus stack", () => "", d => { if (d > 0 && MarksValid()) Generate(); }));
            }
            // always listed; the two that need something to move between are greyed out until then
            bool few = MarkCount() < 2;
            string[] orders = { "Back to front", "Front to back", "As saved" };
            items.Add(new("Shot order", () => Arrows(orders[Get("shotOrder", 0)]),
                d => Set("ui", "shotOrder", Mathf.PosMod(Get("shotOrder", 0) + d, 3)))
                { Values = () => Named("shotOrder", Get("shotOrder", 0), orders) });
            items.Add(new("Shoot all positions", () => "", d => { if (d > 0 && !few && MarksValid()) Shoot(); }) { Disabled = few });
            items.Add(new("Replay sequence", () => ">", d => { if (d > 0 && !few) Open("Replay sequence"); }) { Disabled = few });
        }
        else if (page == "Multiple exposure") BracketPage(items);
        else if (page == "Lens profile") ProfilePage(items);
        else if (page == "More profiles")
        {
            foreach (var camera in Camera.ProfileCameras())
                items.Add(new(camera, () => ">", d => { if (d > 0) Open("camera:" + camera); }));
        }
        else if (page.StartsWith("camera:"))
        {
            var camera = page["camera:".Length..];
            foreach (var lens in Camera.ProfileLenses(camera))
                items.Add(new(LensTitle(lens), () => ">", d =>
                {
                    if (d <= 0) return;
                    var found = Camera.LensProfiles(camera, lens);
                    if (found.Count == 1) Use(found[0].Path); // nothing to choose between
                    else Open($"lens:{camera}|{lens}");
                }));
        }
        else if (page.StartsWith("lens:"))
        {
            var parts = page["lens:".Length..].Split('|');
            foreach (var profile in Camera.LensProfiles(parts[0], parts[1])) items.Add(ProfileRow(profile));
        }
        else if (page == "Calibration")
        {
            items.Add(new("Short", () => "", d => { if (d > 0) TestFocus(5, false); }));
            items.Add(new("Full", () => "", d => { if (d > 0) TestFocus(10, false); }));
            items.Add(new("Fullest", () => "", d => { if (d > 0) TestFocus(10, true); }));
            items.Add(Link("Manual"));
            items.Add(new("Smallest step", () => "", d => { if (d > 0) StepTest(); }));
        }
        else if (page == "Manual")
        {
            // fine steps where they matter
            int[] pauses = [.. Enumerable.Range(0, 21), 25, 30, 35, 40, 45, 50, 60, 70, 80, 90, 100,
                110, 120, 130, 140, 150, 160, 170, 180, 190, 200];
            foreach (int speed in Camera.Speeds)
                items.Add(Steps($"Safe pause, speed {speed}", $"manualPause{speed}", 200, pauses, " ms"));
            items.Add(new("Run tests", () => "", d =>
            {
                if (d > 0) ManualTest(Array.ConvertAll(Camera.Speeds, speed => Get($"manualPause{speed}", 200)));
            }));
        }
        else if (page == "Replay sequence")
        {
            items.Add(new("Play", () => MarksValid() ? "" : "save positions again", d => { if (d > 0 && MarksValid()) Play(); }));
        }
        else items.Add(new("Nothing here yet", () => "", d => { }));

        var panel = (PanelContainer)panelTemplate.Duplicate();
        AddChild(panel);
        panel.GetNode<Label>("Column/Title").Text = page.StartsWith("camera:") ? page["camera:".Length..]
            : page.StartsWith("lens:") ? LensTitle(page[(page.IndexOf('|') + 1)..]) : page;
        var list = panel.GetNode<VBoxContainer>("Column/List");
        var template = list.GetNode<PanelContainer>("RowTemplate");
        template.Hide();
        var opened = new Page(page, panel, list, items);
        pages.Add(opened);
        for (int i = 0; i < items.Count; i++)
        {
            var line = (PanelContainer)template.Duplicate();
            int index = i;
            line.GuiInput += e =>
            {
                if (pages[^1] != opened) return; // only the newest panel takes the mouse
                bool click = e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left };
                // moving over a row opens its values
                if (e is InputEventMouseMotion && (opened.Row != index || !picker.IsOpen))
                {
                    opened.Row = index;
                    OpenValues();
                }
                if (!click) return;
                opened.Row = index;
                if (opened.Items[index].Values != null) OpenValues();
                else { picker.Close(); Change(1); }
            };
            line.Show();
            list.AddChild(line);
        }
        panel.Show();
    }

    // the folder name without an unknown manufacturer
    static string LensTitle(string lens) =>
        (lens.StartsWith("unknown_") ? lens["unknown_".Length..] : lens).Replace('_', ' ');

    void ProfilePage(List<Item> items)
    {
        var found = Cam.CurrentProfiles();
        // one picked from another lens or camera under "More"
        if (Cam.ActiveProfile is { } active && !found.Exists(p => p.Path == active))
            found.Insert(0, new(active, $"{Camera.ProfileName(active)} (other lens)"));
        foreach (var profile in found) items.Add(ProfileRow(profile));
        if (found.Count == 0) items.Add(new("No profiles for this lens", () => "", d => { }) { Disabled = true });
        items.Add(new("More", () => ">", d => { if (d > 0) Open("More profiles"); }));
    }

    Item ProfileRow(Profile profile) =>
        new(profile.Label, () => Cam.ActiveProfile == profile.Path ? "•" : "", d => { if (d > 0) Use(profile.Path); });

    // pick a profile and return to the first list
    void Use(string file)
    {
        if (Cam.Status != "") { Cam.Message = "connect the camera first: a profile is picked for its lens"; return; }
        Cam.SelectProfile(file);
        while (pages.Count > 0 && pages[^1].Name != "Focus automation") Close();
        Open("Lens profile");
    }

    public void Change(int by) => pages[^1].Items[pages[^1].Row].Change(by);

    Item CurrentItem => pages[^1].Items[pages[^1].Row];

    void OpenValues()
    {
        if (CurrentItem.Values is { } values) picker.Open(CurrentItem.Name, values());
        else picker.Close();
    }

    // A: open the values or take the highlighted one; other rows act as before
    public void Accept()
    {
        if (picker.IsOpen) picker.Confirm();
        else if (CurrentItem.Values != null) OpenValues();
        else Change(1);
    }

    public void Capture(int pad, int key)
    {
        bool keyboard = pages[^1].Name == "Keyboard";
        int code = keyboard ? key : pad;
        if (code < 0) return;
        var map = keyboard ? Binds.Keys : Binds.Pad;
        Bindings.Assign(map, listening, code);
        listening = null;
        foreach (var (a, c) in map) Set(keyboard ? "keys" : "pad", a, c);
    }

    public void Step(double delta)
    {
        if (listening != null && (timeout -= delta) <= 0) listening = null;
        var v = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down", 0.3f);
        // D-pad left means "back" (handled by Main), so only the stick lowers values
        foreach (int d in Input.GetConnectedJoypads())
            if (Input.IsJoyButtonPressed(d, JoyButton.DpadLeft)) v = Vector2.Zero;
        var page = pages[^1];
        wait -= delta;
        if (v == Vector2.Zero) wait = 0;
        else if (wait <= 0 && listening == null)
        {
            wait = Mathf.Lerp(0.4f, 0.1f, Math.Min(v.Length(), 1f));
            if (Math.Abs(v.Y) >= Math.Abs(v.X))
            {
                if (picker.IsOpen) picker.Move(Math.Sign(v.Y));
                else page.Row = Mathf.PosMod(page.Row + Math.Sign(v.Y), page.Items.Count);
            }
            else if (v.X < 0 || !IsAction(page)) Change(Math.Sign(v.X));
        }
        Position = new Vector2(Math.Min(12, GetViewportRect().Size.X - Size.X - 12), Position.Y);
        foreach (var open in pages)
        {
            // a list too long for the screen shows a window that follows the chosen row
            int fit = Math.Max(4, (int)((GetViewportRect().Size.Y - Position.Y - 80) / (Theme.DefaultFontSize * 1.4f + 24)));
            int first = Math.Clamp(open.Row - fit / 2, 0, Math.Max(0, open.Items.Count - fit));
            for (int i = 0; i < open.Items.Count; i++)
            {
                var line = open.List.GetChild<PanelContainer>(i + 1); // 0 is the template
                line.Visible = i >= first && i < first + fit;
                line.GetNode<Label>("Pair/Name").Text = open.Items[i].Name;
                line.GetNode<Label>("Pair/Value").Text = open.Items[i].Value();
                line.GetNode<Label>("Pair/Value").SelfModulate = open.Items[i].Tint?.Invoke() ?? Colors.White;
                line.AddThemeStyleboxOverride("panel", i == open.Row ? Selected : Normal);
                line.Modulate = new Color(1, 1, 1, open.Items[i].Disabled ? 0.4f : 1);
            }
            open.Panel.ResetSize();
        }
        if (picker.IsOpen && pages.Count > 0)
        {
            var newest = pages[^1];
            picker.Sync(newest.Items[newest.Row].Values());
            picker.Beside(newest.Panel.GetGlobalRect(), newest.List.GetChild<Control>(newest.Row + 1).GlobalPosition.Y);
        }
    }
}
