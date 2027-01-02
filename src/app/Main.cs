using Godot;
using System.Linq;
using System;
using System.Buffers.Binary;

public partial class Main : Node2D
{
    Camera cam;
    Sprite2D view;
    Line2D box;
    Label hud;
    Menu menu;
    ConfirmDialog dialog;
    SideMenu side;
    Gallery gallery;
    bool stickLogged;
    ulong sideDownAt; // View is down and not yet a tap or a hold; 0 = no
    const ulong HoldMs = 600;
    FocusMarks marks;
    bool measuring;
    int lastFocusMode = -1;
    bool stacking;
    InfoOverlay info;
    GuideOverlay guides;
    Vector2 pictureSize = new(1200, 800);
    Histogram histogram;
    PlayOverlay playing;
    Button stop; // under the progress message, while a job can be stopped
    SettingsMenu settings;
    ManualWindow manual;
    RecordOverlay recording;
    ShaderMaterial zebra;
    readonly Bindings binds = new();
    bool desktopWarned; // once per run
    ulong padAt, keyAt;
    bool padSeen;
    bool l2Held;
    Frame shown;
    Vector2 whole = new(5568, 3712), point;
    bool havePoint, r2Held;
    Vector2 look, headerArea, headerCenter, lastSent;
    int zoom, rot;
    int? forced;
    double sinceSend;
    readonly System.Collections.Generic.Dictionary<string, ulong> lastSeen = new();

    public override void _Ready()
    {
        view = GetNode<Sprite2D>("View");
        box = GetNode<Line2D>("View/Box");
        hud = GetNode<Label>("UI/Hud");
        var bar = new StyleBoxFlat { BgColor = new Color(0.08f, 0.08f, 0.08f, 0.9f) };
        bar.SetContentMarginAll(10);
        bar.SetCornerRadiusAll(6);
        hud.AddThemeStyleboxOverride("normal", bar);
        hud.AddThemeFontSizeOverride("font_size", 24);
        var mode = "auto";
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--usb") mode = "usb";
            if (args[i] == "--wifi") mode = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : "scan";
            if (args[i] == "--guid" && i + 1 < args.Length) WiFi.Guid = Convert.FromHexString(args[i + 1]);
        }
        cam = new Camera(mode);
        menu = GetNode<Menu>("UI/Menu");
        menu.Cam = cam;
        dialog = GetNode<ConfirmDialog>("UI/ConfirmDialog");
        dialog.Binds = binds;
        DialogButtons.UsingPad = Input.GetConnectedJoypads().Count > 0;
        T Add<T>(string scene) where T : Node
        {
            var node = GD.Load<PackedScene>(scene).Instantiate<T>();
            GetNode("UI").AddChild(node);
            GetNode("UI").MoveChild(node, 1); // below the dialogs
            return node;
        }
        info = Add<InfoOverlay>("res://src/overlays/InfoOverlay.tscn");
        side = Add<SideMenu>("res://src/menus/SideMenu.tscn");
        side.Load(binds);
        marks = Add<FocusMarks>("res://src/focus/FocusMarks.tscn");
        side.SetPositions = EnterPositions;
        side.OpenGallery = OpenGallery;
        side.Cam = cam;
        side.TestFocus = StartFocusTest;
        GetNode("UI").AddChild(manual = ManualWindow.Create(cam, side, StartManualCalibration));
        GetNode("UI").MoveChild(manual, dialog.GetIndex());
        manual.Theme = side.Theme;
        side.OpenManual = () => { side.Toggle(); manual.Open(); };
        side.StepTest = StartStepTest;
        side.ConfirmManual = onContinue => dialog.Warn(
            "Camera and lenses often do not report reliable focus position information. Manual focus mode can therefore be [b]very[/b] unreliable, to the point of not being useful at all.",
            onContinue);
        marks.Side = side;
        marks.Calibration = () => cam.Calibration;
        marks.Picked = GoToSelected;
        marks.SortAsked = () => OrderByDistance(side.Get("positionsSort", 0) == 0);
        marks.ClearAsked = () => dialog.Open("Clear all positions?", () => marks.Clear());
        side.MarkCount = () => marks.Marks.Count;
        side.MarksValid = () => true; // positions are absolute
        side.Generate = () => { marks.Fill(side.Get("stackCount", 5)); side.ShowAutomation(); };
        side.Shoot = StartStack;
        side.Play = StartPlay;
        side.Dump = () => cam.Commands.Enqueue(("dump", []));
        side.Bracket = StartBracket;
        side.SetBracketEnd = SetBracketEnd;
        side.EndText = EndText;
        side.BracketProblem = BracketProblem;
        side.Changed = ApplySettings;
        guides = new GuideOverlay { Setting = side.Get, MouseFilter = Control.MouseFilterEnum.Ignore };
        GetNode("UI").AddChild(guides);
        GetNode("UI").MoveChild(guides, 0); // under everything else
        side.PictureSize = () => pictureSize;
        GetNode("UI").AddChild(histogram = new Histogram { Position = new Vector2(12, 500) });
        GetNode("UI").AddChild(playing = new PlayOverlay());
        GetNode("UI").MoveChild(playing, dialog.GetIndex()); // under the dialogs
        GetNode("UI").AddChild(recording = new RecordOverlay());
        GetNode("UI").MoveChild(recording, dialog.GetIndex());
        GetNode("UI").AddChild(settings = SettingsMenu.Create(cam, binds));
        settings.App = side;
        settings.Theme = side.Theme;
        settings.Apply();
        SetupExtras();
        menu.OpenSettings = () => { menu.Toggle(); settings.Open(); };
        stop = new Button { Text = "Stop", FocusMode = Control.FocusModeEnum.None, Visible = false };
        DialogButtons.Outline(stop, Colors.White);
        stop.AddThemeFontSizeOverride("font_size", 22);
        stop.AddThemeConstantOverride("icon_max_width", 32);
        stop.Pressed += () => cam.CancelStack = true;
        GetNode("UI").AddChild(stop);
        GetNode("UI").MoveChild(stop, dialog.GetIndex());
        view.Material = zebra = new ShaderMaterial { Shader = GD.Load<Shader>("res://src/overlays/zebra.gdshader") };
        ApplySettings();
        gallery = new Gallery();
        gallery.Hint = action => DialogButtons.UsingPad ? DialogButtons.Picture(gallery, binds.Pad[action]) : null;
        gallery.Init(cam);
        GetNode("UI").AddChild(gallery);
        GetNode("UI").MoveChild(gallery, dialog.GetIndex()); // over the live view UI, under the dialogs
        GetTree().AutoAcceptQuit = false; // ask first when the window is closed
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) AskQuit();
    }

    public override void _ExitTree() => cam.Stop();

    bool escapeLast;

    // Desktop layout sends a key along with the button (B + Esc, A + Enter),
    // or on a Steam Deck only the key.
    void DetectDesktopMode(InputEvent e)
    {
        ulong now = Time.GetTicksMsec();
        if (e is InputEventJoypadButton { Pressed: true }) { padAt = now; padSeen = true; }
        else if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.Enter }) (keyAt, escapeLast) = (now, ((InputEventKey)e).Keycode == Key.Escape);
        else return;
        bool twin = padAt > 0 && keyAt > 0 && Math.Abs((long)padAt - (long)keyAt) < 100;
        bool keysOnly = !padSeen && OS.GetDistributionName() == "SteamOS";
        if (twin || keysOnly)
        {
            // A + Enter must leave the dialog that A has just opened; only Esc is undone
            bool escape = escapeLast;
            if (dialog.ShowingNotice || (dialog.Visible && !escape)) return;
            if (escape) dialog.Hide(); // Esc from the B button may just have opened it
            if (desktopWarned) return;
            desktopWarned = true;
            dialog.Notice("The Steam Deck controls are in desktop mode.\nSwitch to gamepad mode, or buttons will misbehave.");
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (settings.Visible || manual.Visible) return;
        DialogButtons.Track(e);
        DetectDesktopMode(e);
        if (gallery.Visible && e is InputEventJoypadMotion { Axis: JoyAxis.LeftX } motion)
        {
            bool pushed = Math.Abs(motion.AxisValue) > 0.5f;
            if (pushed && !stickLogged) GD.Print($"{Time.GetTicksMsec()} left stick X = {motion.AxisValue}");
            stickLogged = pushed;
        }
        int padCode = binds.PadCode(e), keyCode = Bindings.KeyCode(e);
        // digits and the like go into a focus pull time field
        if (marks.Visible && !dialog.Visible && !stacking && e is InputEventKey typing && marks.Type(typing)) return;
        string a = binds.Action(padCode, keyCode);
        if (side.Visible && padCode == (int)JoyButton.DpadLeft && !dialog.Visible) { side.Back(); return; }
        if (padCode >= 0 || keyCode >= 0) GD.Print($"{Time.GetTicksMsec()} {e.AsText()} -> {a}");
        // before the burst filter below: the notice does its own
        if (dialog.ShowingNotice) { dialog.Handle(e, a); return; }

        // one physical press can arrive as a burst, or as both a button and a key
        if (a != null)
        {
            ulong now = Time.GetTicksMsec();
            bool repeat = lastSeen.TryGetValue(a, out var before) && now - before < 200;
            repeat |= a is "quit" or "menu" && lastSeen.TryGetValue("center", out var b) && now - b < 200;
            lastSeen[a] = now;
            if (repeat) return;
        }
        if (testing && stacking)
        {
            if (a == "center") cam.CancelStack = true; // nothing else while the test runs
            return;
        }
        if (dialog.Visible) { dialog.Handle(e, a); return; }
        if (a == "auto" && side.Visible && side.OnGhostPage) { ClearGhost(); return; } // X
        if (a == "quit") { AskQuit(); return; }
        if (resultsPage is { Visible: true }) { resultsPage.Handle(a); return; }
        // zoom and rotate carry on to their usual handling
        if (testing && a is not ("in" or "out" or "rotate")) { FocusTestInput(a); return; }
        // tap or hold is decided in _Process; in the gallery a press just closes it
        if (a == "side" && !gallery.Visible) { sideDownAt = Time.GetTicksMsec(); return; }
        if (gallery.Visible)
        {
            if (a is "gallery" or "side") gallery.Close();
            if (a == "shoot") gallery.Accept();
            if (a == "auto") AskDelete();
            if (a == "rotate") Download();
            if (a == "center") gallery.Back();
            if (a is "in" or "out") gallery.Zoom(a == "in" ? 1 : -1);
            if (e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.DpadLeft } or InputEventKey { Pressed: true, Echo: false, Keycode: Key.Left }) gallery.Flip(-1);
            if (e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.DpadRight } or InputEventKey { Pressed: true, Echo: false, Keycode: Key.Right }) gallery.Flip(1);
            if (!gallery.Visible) LeftGallery();
            return;
        }
        if (stacking)
        {
            if (a == "center") cam.CancelStack = true;
            return;
        }
        if (a == "menu")
        {
            if (marks.Visible) { if (!stacking) marks.ToggleOptions(); return; } // L2: position options
            if (side.Visible) side.Toggle();
            menu.Toggle();
            return;
        }
        if (a == "gallery")
        {
            OpenGallery();
            return;
        }
        // R2 still focuses from menu pages outside focus automation
        if (side.Visible && (a != "af" || side.InAutomation))
        {
            if (a == "shoot") side.Accept();
            if (a == "center") side.Back();
            return;
        }
        if (marks.Visible && !menu.Visible)
        {
            if (a == "shoot")
            {
                if (marks.InOptions || marks.InPull) marks.Activate();
                else SavePosition();
                return;
            }
            if (a == "auto") { if (!marks.InOptions && !marks.InPull) marks.Delete(); return; }
            if (a == "rotate") // Y: focus pull options of the selected position
            {
                if (!marks.TogglePull()) cam.Message = "save a position first";
                return;
            }
            if (a == "center")
            {
                if (!marks.Back()) side.ShowAutomation();
                return;
            }
        }
        if (menu.Visible && a == "center") { if (!menu.Back()) menu.Toggle(); return; }
        if (menu.Visible && a == "shoot") { menu.Accept(); return; } // no photo while the menu is open
        if (a == "auto")
        {
            if (menu.Visible) menu.Auto();
            else ToggleLock();
        }
        if (a == "shoot" && (cam.VideoMode || cam.Recording != null))
        {
            cam.Commands.Enqueue((a, [])); // starts or stops recording
            return;
        }
        if (a == "shoot")
        {
            cam.Commands.Enqueue((a, []));
            if (menu.ResetAfterShot) { zoom = 0; point = look = whole / 2; }
            lastSent = -Vector2.One;
            cam.Commands.Enqueue(("zoom", [(uint)zoom])); // the camera may drop zoom on capture
        }
        if (a == "af") TryAutofocus();
        if (a == "center") point = look = whole / 2;
        if (a is "in" or "out")
        {
            zoom = Math.Clamp(zoom + (a == "in" ? 1 : -1), 0, cam.ZoomWidths.Length > 0 ? cam.ZoomWidths.Length : 5);
            cam.Commands.Enqueue(("zoom", [(uint)zoom]));
            look = point;
            headerArea = Vector2.Zero;
            lastSent = -Vector2.One;
        }
    }

    // Manual focus mode: R2 is off while setting positions, and elsewhere it asks
    // before discarding the saved ones. (The focus automation menu never gets here.)
    void TryAutofocus()
    {
        if (!ManualAf && ManualFocus && marks.Visible) cam.Message = "R2 is off in manual focus mode: use L4";
        else if (!ManualAf && ManualFocus && marks.Marks.Count > 0)
            dialog.Warn("You have set focus positions. Using autofocus will clear your saved positions.",
                () => marks.Clear(), "Clear positions");
        else
        {
            SendPoint(point);
            cam.Commands.Enqueue(("af", []));
            if (zoom > 0) SendPoint(look);
        }
    }

    void AskQuit()
    {
        int left = cam.Jobs.Count;
        var warning = left > 0 ? $"\n{left} download(s) or deletion(s) not finished" : "";
        dialog.Open("Exit Beseda Nikon?" + warning, () => GetTree().Quit());
    }

    void AskDelete()
    {
        if (gallery.Current is not { } photo) return;
        bool raw = System.IO.Path.GetExtension(photo.Name).ToUpperInvariant() is ".NEF" or ".NRW";
        var note = raw ? "This RAW file has no JPEG copy." : "Its RAW file is deleted too, if there is one.";
        dialog.Open($"Delete {photo.Name}?\n{note}",
            () => cam.Jobs.Enqueue(new CardJob(photo, null)));
    }

    void Download()
    {
        if (gallery.Current is not { } photo) return;
        var folder = SaveFolder();
        if (folder == null) cam.Message = "no usable pictures folder: set save_dir in ui.cfg";
        else cam.Jobs.Enqueue(new CardJob(photo, folder));
    }

    // [gallery] save_dir in ui.cfg; empty means the system's pictures folder
    string SaveFolder()
    {
        var folder = side.Config.GetValue("gallery", "save_dir", "").AsString().Trim();
        if (folder == "") folder = OS.GetSystemDir(OS.SystemDir.Pictures);
        else if (folder == "~" || folder.StartsWith("~/"))
            folder = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile) + folder[1..];
        return System.IO.Path.IsPathFullyQualified(folder) ? folder : null;
    }

    void OpenGallery()
    {
        if (marks.Visible || stacking) return;
        // browsing the card stops live view, which would end the recording
        if (cam.Recording != null) { cam.Message = "stop recording first"; return; }
        if (menu.Visible) menu.Toggle();
        if (side.Visible) side.Toggle();
        histogram.Visible = false;
        gallery.Open();
    }

    // a short press of View toggles the menu, holding it opens the gallery
    void CheckView()
    {
        if (sideDownAt == 0) return;
        if (dialog.Visible) sideDownAt = 0;
        else if (!binds.Held("side"))
        {
            sideDownAt = 0;
            if (stacking || marks.Visible) return;
            if (menu.Visible) menu.Toggle();
            side.Toggle();
        }
        else if (Time.GetTicksMsec() - sideDownAt >= HoldMs)
        {
            sideDownAt = 0;
            OpenGallery();
        }
    }

    // live view comes back: restore what the screen and camera had
    void LeftGallery()
    {
        histogram.Visible = side.Get("histogram", 0) == 1;
        cam.Commands.Enqueue(("zoom", [(uint)zoom]));
        lastSent = -Vector2.One;
    }

    bool panned; // the view was last moved with the left stick
    bool ManualFocus => side.Get("focusMode", 0) >= 1;
    bool ManualAf => side.Get("focusMode", 0) == 2; // autofocus sets, manual replays

    void EnterPositions()
    {
        side.Toggle();
        marks.Manual = ManualFocus;
        marks.Enter();
        ShowPrompts();
        // manual positions are counted from the far limit, so go there first
        if (ManualFocus) Run("range", []);
    }

    // hand a long job to the camera; input is limited to B until it ends
    void Run(string name, uint[] args)
    {
        cam.CancelStack = cam.StackFailed = false;
        cam.Stacking = stacking = measuring = true;
        cam.Commands.Enqueue((name, args));
    }

    bool? ordering; // AF positions have to be measured before they can be ordered
    bool orderingExact;
    System.Collections.Generic.List<int> toMeasure; // set while measuring for a replay

    void OrderByDistance(bool backToFront)
    {
        if (ManualFocus) { marks.SetDistances(marks.Marks.ConvertAll(m => m.Steps).ToArray(), true); return; }
        if (cam.Status != "" || stacking) return;
        var spots = new System.Collections.Generic.List<uint>();
        foreach (var m in marks.Marks) spots.AddRange([(uint)m.Point.X, (uint)m.Point.Y, AreaOf(m.Zoom)]);
        ordering = backToFront;
        orderingExact = !cam.FastMeasure;
        cam.Distances = null;
        Run("distances", spots.ToArray());
    }

    // recall the selected position
    void GoToSelected()
    {
        var mark = marks.Current;
        if (mark == null || stacking || cam.Status != "") return;
        if (ManualFocus) { cam.Goal = mark.Steps; return; }
        point = mark.Point;
        look = mark.Look;
        zoom = mark.Zoom;
        headerArea = Vector2.Zero;
        lastSent = -Vector2.One; // afterwards the view goes back where it was
        cam.Commands.Enqueue(("recall", [(uint)point.X, (uint)point.Y, AreaOf(zoom)]));
    }

    // width of the camera's zoom area for a zoom level, 0 = whole frame
    uint AreaOf(int level) =>
        level > 0 && level <= cam.ZoomWidths.Length ? cam.ZoomWidths[level - 1] : 0;

    void SavePosition()
    {
        if (cam.Status != "" || cam.Driving || cam.Goal >= 0) return;
        if (!ManualFocus) marks.Add(point, -1, zoom, look);
        else if (ManualAf && cam.LensPosition < 0) // autofocused: find where the lens is
        {
            saving = (point, zoom, look);
            cam.Measured = -1;
            Run("locate", []);
        }
        else
        {
            var spot = (point, zoom, look);
            if (cam.FocusRange > 0) MeasureSpot(spot, false);
            else dialog.Open("Lens range unknown.\nRe-measure range after setting zoom position?",
                () => MeasureSpot(spot, true), () => MeasureSpot(spot, false));
        }
    }

    (Vector2 Point, int Zoom, Vector2 Look)? saving; // spot waiting for its measurement

    // the position is added once the camera has measured it (FinishStack)
    void MeasureSpot((Vector2 Point, int Zoom, Vector2 Look) spot, bool remeasureRange)
    {
        if (cam.Status != "" || stacking) return;
        saving = spot;
        cam.Measured = -1;
        Run("measure", [remeasureRange ? 1u : 0u]);
    }

    void StartStack()
    {
        if (cam.Status != "" || cam.Driving) return; // not connected, or lens busy
        if (!ManualFocus)
        {
            // Already sorted: shoot in that order instead of measuring everything again.
            // "As saved" (2) still means the order the positions were added in.
            int shotOrder = side.Get("shotOrder", 0);
            var shots = marks.Marks.ToList();
            if (shotOrder != 2 && shots.All(m => m.Order > 0))
            {
                shots = shots.OrderBy(m => m.Order).ToList();
                shotOrder = 2; // tells the camera not to sort
            }
            var spots = new System.Collections.Generic.List<uint>
                { (uint)shotOrder, (uint)whole.X, (uint)whole.Y };
            foreach (var m in shots)
            {
                uint area = AreaOf(m.Zoom);
                spots.AddRange([(uint)m.Point.X, (uint)m.Point.Y, area]);
            }
            side.Toggle();
            zoom = 0;
            cam.Shot = 0;
            Run("afshoot", spots.ToArray());
            measuring = false; // come back to the menu afterwards
            return;
        }
        var targets = marks.Marks.ConvertAll(m => m.Steps);
        int order = side.Get("shotOrder", 0); // 0 back to front, 1 front to back, 2 as saved
        if (order < 2) targets.Sort();
        if (order == 0) targets.Reverse();
        var moves = targets.ConvertAll(t => (uint)t).ToArray();
        side.Toggle();
        cam.Shot = 0;
        cam.CancelStack = cam.StackFailed = false;
        cam.Stacking = stacking = true;
        cam.Commands.Enqueue(("stack", moves));
    }

    // Replay needs the distance of every position. Autofocus positions that have not
    // been measured the accurate way are measured first.
    void StartPlay()
    {
        if (cam.Status != "" || cam.Driving) return;
        var missing = Enumerable.Range(0, marks.Marks.Count).Where(i => !marks.Marks[i].Exact).ToList();
        side.Toggle();
        if (missing.Count == 0) { Replay(); return; }
        var spots = new System.Collections.Generic.List<uint>();
        foreach (var m in missing.Select(i => marks.Marks[i]))
            spots.AddRange([(uint)m.Point.X, (uint)m.Point.Y, AreaOf(m.Zoom)]);
        toMeasure = missing;
        cam.FastMeasure = false;
        cam.Distances = null;
        Run("distances", spots.ToArray());
    }

    // move the lens through the positions, in the order they were placed
    void Replay()
    {
        var args = new System.Collections.Generic.List<uint>();
        foreach (var m in marks.Marks)
            args.AddRange([(uint)(ManualFocus ? m.Steps : m.Distance), (uint)m.TransitMs, (uint)m.HoldMs, (uint)m.Ease]);
        playing.Letters = string.Concat(marks.Marks.Select(m => m.Letter));
        cam.CancelStack = cam.StackFailed = false;
        cam.Stacking = stacking = true;
        measuring = false; // back to the menu afterwards
        cam.Commands.Enqueue(("play", args.ToArray()));
    }

    void FinishStack()
    {
        stacking = false;
        if (ordering != null) marks.SetDistances(cam.Distances, orderingExact);
        ordering = null;
        if (saving is { } spot && cam.Measured >= 0) marks.Add(spot.Point, cam.Measured, spot.Zoom, spot.Look);
        saving = null;
        cam.Commands.Enqueue(("zoom", [(uint)zoom]));
        lastSent = -Vector2.One;
        if (toMeasure is { } measured)
        {
            toMeasure = null;
            measuring = false;
            cam.FastMeasure = side.Get("measureMode", 1) == 0; // back to the setting
            // go on to the replay, unless measuring failed or was stopped
            if (cam.Distances != null && !cam.CancelStack)
            {
                marks.SetMeasured(measured, cam.Distances);
                Replay();
            }
            else side.ShowAutomation();
            return;
        }
        if (bracketing) side.ShowPage("Multiple exposure");
        else if (!measuring) side.ShowAutomation();
        bracketing = false;
        measuring = false;
        if (testing) ShowTestResults();
    }

    int messageCount;
    string lastStatus = "";
    ulong messageAt, statusAt;

    // Status bar: messages and errors stay for five seconds
    void ShowNotice()
    {
        ulong now = Time.GetTicksMsec();
        if (cam.MessageCount != messageCount) { messageCount = cam.MessageCount; messageAt = now; }
        if (cam.Status != lastStatus) { lastStatus = cam.Status; statusAt = now; }
        var text = cam.Status != "" ? (now - statusAt < 5000 ? cam.Status : "No camera connected")
            : stacking || (messageCount > 0 && now - messageAt < 5000) ? cam.Message : "";
        hud.Text = text;
        // the progress screen says it all; only a lost camera is still worth a line
        hud.Visible = text != "" && !(testing && stacking && cam.Status == "");
        hud.Size = Vector2.Zero; // shrink to the text
        hud.Position = new Vector2((GetViewportRect().Size.X - hud.Size.X) / 2, marks.Visible || testing ? GetViewportRect().Size.Y - 170 : 80);
        stop.Visible = stacking && !testing && !gallery.Visible && !dialog.Visible;
        if (stop.Visible)
        {
            DialogButtons.SetIcon(stop, binds.Pad["center"]);
            stop.Text = DialogButtons.UsingPad ? "Stop" : "Stop (C)";
            stop.Size = Vector2.Zero;
            // inside the replay panel, else centred under the message
            var at = playing.Visible ? playing.StopAt
                : new Vector2(GetViewportRect().Size.X / 2, hud.Visible ? hud.Position.Y + hud.Size.Y + 8 : GetViewportRect().Size.Y - 120);
            stop.Position = at - new Vector2(stop.Size.X / 2, 0);
        }
        if (Input.IsKeyPressed(Key.F9) && !dumpHeld) cam.Commands.Enqueue(("dump", []));
        dumpHeld = Input.IsKeyPressed(Key.F9);
    }
    bool dumpHeld;

    void ApplySettings()
    {
        // positions saved in one focus mode mean nothing in the other
        if (marks != null && lastFocusMode >= 0 && lastFocusMode != side.Get("focusMode", 0)) marks.Marks.Clear();
        lastFocusMode = side.Get("focusMode", 0);
        cam.FromLast = side.Get("zoomFrom", 0) == 1;
        cam.FastMeasure = side.Get("measureMode", 1) == 0;
        histogram.Visible = side.Get("histogram", 0) == 1;
        bool stripes = side.Get("zebraOn", 0) == 1;
        zebra.SetShaderParameter("high", stripes ? side.Get("zebraHi", 95) / 100f : 2f);
        zebra.SetShaderParameter("low", stripes ? side.Get("zebraLo", 5) / 100f : -1f);
        zebra.SetShaderParameter("clipping", side.Get("clipping", 0) == 1);
        int font = side.Get("menuSize", 26);
        menu.Theme.DefaultFontSize = side.Theme.DefaultFontSize = font;
        // both menus widen and narrow with their text
        menu.CustomMinimumSize = new Vector2(font * 15, 0);
        menu.ResetSize();
        side.SetWidth(font * 15);
        dialog.SetTextSize(font);
    }

    void SendPoint(Vector2 p)
    {
        lastSent = p;
        cam.Commands.Enqueue(("point", [(uint)p.X, (uint)p.Y]));
    }

    // Size of the area on screen, in the same units as the focus point
    Vector2 Area() => zoom == 0 ? whole
        : !cam.ZoomOk ? whole / (1 + zoom)
        : headerArea.X > 0 && headerArea.X < whole.X ? headerArea
        : whole / (1 << zoom);

    Vector2 ClampView(Vector2 v) => v.Clamp(Area() / 2, whole - Area() / 2);

    // Left stick: move the spot and keep it in the middle of the view.
    // Near an edge the view stops (each axis separately) and only the spot moves.
    void Pan(Vector2 by)
    {
        point = (point + by).Clamp(Vector2.Zero, whole - Vector2.One);
        look = ClampView(point);
        panned = true;
    }

    // Right stick: move the spot; the view follows when it gets near an edge
    void MoveSpot(Vector2 by)
    {
        panned = false;
        point = (point + by).Clamp(Vector2.Zero, whole - Vector2.One);
        var room = Area() * 0.4f;
        look = ClampView(look.Clamp(point - room, point + room));
    }

    // Header layout follows other Nikon bodies; not verified on a Z50.
    void ReadHeader(byte[] h, int w, int hgt)
    {
        rot = 0;
        ReadOnlySpan<byte> size = [(byte)(w >> 8), (byte)w, (byte)(hgt >> 8), (byte)hgt];
        int b = h.AsSpan().IndexOf(size);
        if (b < 0 || h.Length < b + 30) return;
        ushort U(int o) => BinaryPrimitives.ReadUInt16BigEndian(h.AsSpan(b + o));
        if (U(4) < w || U(6) < hgt) return;
        whole = new(U(4), U(6));
        rot = h[b + 29] switch { 1 => -90, 2 => 90, _ => 0 };
        headerArea = new(U(8), U(10));
        headerCenter = new(U(12), U(14));
        if (!havePoint) { point = look = new(U(20), U(22)); havePoint = true; }
    }

    public override void _Process(double delta)
    {
        if (settings.Visible || manual.Visible) return;
        CheckView();
        cam.WantPinpoint = testing || (!ManualFocus && (marks.Visible || stacking || side.InAutomation));
        if (gallery.Visible)
        {
            var stick = Vector2.Zero;
            foreach (int pad in Input.GetConnectedJoypads())
            {
                var right = new Vector2(Input.GetJoyAxis(pad, JoyAxis.RightX), Input.GetJoyAxis(pad, JoyAxis.RightY));
                if (right.Length() > 0.15f) stick += right;
            }
            stick.X += (Input.IsKeyPressed(Key.D) ? 1 : 0) - (Input.IsKeyPressed(Key.A) ? 1 : 0);
            stick.Y += (Input.IsKeyPressed(Key.S) ? 1 : 0) - (Input.IsKeyPressed(Key.W) ? 1 : 0);
            if (!dialog.Visible) gallery.Step(delta, stick);
            hud.Visible = false;
            guides.Show(null);
            return;
        }
        var f = cam.Latest;
        view.Visible = f != null;
        if (f == null) guides.Show(null);
        if (f != null && f != shown)
        {
            var img = new Image();
            if (img.LoadJpgFromBuffer(f.Jpeg) == Error.Ok)
            {
                view.Texture = ImageTexture.CreateFromImage(img);
                ReadHeader(f.Header, img.GetWidth(), img.GetHeight());
                if (!havePoint) { point = look = whole / 2; havePoint = true; }
                if (histogram.Visible) histogram.Feed(img);
                shown = f;
            }
        }
        cam.CountdownMs = new[] { 0, 2000, 5000, 10000, 20000 }[side.Get("countdown", 0)];
        int chosen = side.Get("rotation", -1); // View menu; -1 = auto
        forced = chosen == -1 ? null : chosen;
        if (forced != null) rot = forced.Value;
        else if (shown != null && view.Texture != null) ReadHeader(shown.Header, view.Texture.GetWidth(), view.Texture.GetHeight());

        if (menu.Visible && !dialog.Visible) menu.Step(delta);
        if (side.Visible && !dialog.Visible) side.Step(delta);
        if (marks.Visible && !dialog.Visible && !stacking) marks.Step(delta);
        if (stacking && !cam.Stacking) FinishStack();
        var free = GetViewportRect().Size - new Vector2(256 + 12, 100 + 12);
        int corner = side.Get("histogramCorner", 0);
        // on the same edge as the info bar, step past it
        bool shared = side.Get("info", 1) == 1 && (corner >= 2) == (side.Get("overlayTop", 0) == 1);
        // one overlay padding between the screen edge and the bar, another up to the histogram
        int gap = side.Get("overlayPad", side.Get("overlaySize", 32) / 2);
        // it is drawn over the test results, so it is put away while they show
        histogram.Visible = side.Get("histogram", 0) == 1 && !testing && resultsPage is not { Visible: true };
        histogram.Position = new Vector2(corner % 2 == 0 ? free.X : 12,
            !shared ? (corner < 2 ? free.Y : 60)
            : corner < 2 ? GetViewportRect().Size.Y - info.Block - 2 * gap - 100 : info.Block + 2 * gap);
        info.Visible = !testing && !menu.Visible && side.Get("info", 1) == 1;
        int textSize = side.Get("overlaySize", 32);
        bool top = side.Get("overlayTop", 0) == 1;
        info.Update(cam, zoom, rot, forced == null, textSize, top, side.Get("overlayPad", textSize / 2), cam.AeLocked);
        playing.TextSize = side.Theme.DefaultFontSize;
        // clear of the info bar when that is at the bottom
        playing.Bottom = info.Visible && !top ? info.Block + 2 * gap : 24;
        playing.Update(cam.Stage);
        UpdateExtras();
        recording.TextSize = side.Theme.DefaultFontSize;
        recording.Top = info.Visible && top ? info.Block + 2 * gap : 12;
        recording.Update(cam.Recording);
        var pan = menu.Visible || side.Visible ? Vector2.Zero : Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down");
        float Axis(Key minus, Key plus) => (Input.IsKeyPressed(plus) ? 1 : 0) - (Input.IsKeyPressed(minus) ? 1 : 0);
        var spot = new Vector2(Axis(Key.A, Key.D), Axis(Key.W, Key.S));
        foreach (int pad in Input.GetConnectedJoypads())
        {
            var right = new Vector2(Input.GetJoyAxis(pad, JoyAxis.RightX), Input.GetJoyAxis(pad, JoyAxis.RightY));
            if (right.Length() > 0.15f) spot += right;
        }
        // in position mode the D-pad belongs to the list, not to panning
        bool listKeys = Input.IsKeyPressed(Key.Up) || Input.IsKeyPressed(Key.Down) || Input.IsKeyPressed(Key.Left) || Input.IsKeyPressed(Key.Right);
        foreach (int pad in Input.GetConnectedJoypads())
            listKeys |= Input.IsJoyButtonPressed(pad, JoyButton.DpadUp) || Input.IsJoyButtonPressed(pad, JoyButton.DpadDown)
                || Input.IsJoyButtonPressed(pad, JoyButton.DpadLeft) || Input.IsJoyButtonPressed(pad, JoyButton.DpadRight);
        if (marks.Visible && (listKeys || marks.InOptions || marks.InPull)) pan = Vector2.Zero;

        // L4 (or M) held: left stick up/down drives the lens instead of panning
        bool l4 = false, shift = Input.IsKeyPressed(Key.Shift);
        float leftY = 0;
        bool focusing = !side.Visible && !stacking && resultsPage is not { Visible: true } && (binds.Held("mf") || shift);
        foreach (int pad in Input.GetConnectedJoypads())
            {
            l4 |= Input.IsJoyButtonPressed(pad, JoyButton.Paddle2);
            float y = Input.GetJoyAxis(pad, JoyAxis.LeftY);
            if (Math.Abs(y) > 0.15f && Math.Abs(y) > Math.Abs(leftY)) leftY = y;
        }
        if (focusing)
        {
            float drive = leftY != 0 ? leftY : pan.Y; // stick, else arrow keys
            float push = Math.Min(Math.Abs(drive), 1);
            if (push > 0 && !dialog.Visible && cam.Commands.IsEmpty && !cam.Driving)
            {
                uint step = (uint)(5 + 395 * push * push * push); // fine near centre, fast at full tilt
                cam.Driving = true;
                cam.Commands.Enqueue(("mf", [drive < 0 ? 2u : 1u, step]));
            }
            pan = Vector2.Zero;
        }
        sinceSend += delta;
        if (havePoint && !dialog.Visible && !side.Visible && !stacking && resultsPage is not { Visible: true })
        {
            // a direction on the screen as a direction in the camera's picture
            Vector2 Turn(Vector2 m)
            {
                m *= Mirror;
                return rot switch { 90 => new(-m.Y, m.X), -90 => new(m.Y, -m.X), 180 => -m, _ => m };
            }
            float speed = (float)(Area().X * 0.6 * delta);
            if (pan != Vector2.Zero) Pan(Turn(pan) * speed);
            if (spot != Vector2.Zero) MoveSpot(Turn(spot) * speed);
            var target = zoom > 0 ? look : point;
            if (target.DistanceTo(lastSent) >= 1 && sinceSend > 0.12 && cam.Commands.Count < 2)
            {
                SendPoint(target);
                sinceSend = 0;
            }
        }

        if (view.Texture != null) Layout(view.Texture.GetSize());
        ShowNotice();
    }

    // -1 on the axes of the screen that are mirrored: none, horizontal, vertical, both
    Vector2 Mirror
    {
        get
        {
            int m = side.Get("mirror", 0);
            return new((m & 1) != 0 ? -1 : 1, (m & 2) != 0 ? -1 : 1);
        }
    }

    void Layout(Vector2 tex)
    {
        var area = Area();
        bool digital = zoom > 0 && !cam.ZoomOk;
        var crop = new Rect2(Vector2.Zero, tex); // part of the image shown
        if (digital)
        {
            crop.Size = area * tex / whole;
            crop.Position = (look * tex / whole - crop.Size / 2).Clamp(Vector2.Zero, tex - crop.Size);
        }
        view.RegionEnabled = digital;
        view.RegionRect = crop;
        var screen = GetViewportRect().Size;
        bool sideways = Math.Abs(rot) == 90;
        var turned = sideways ? new Vector2(crop.Size.Y, crop.Size.X) : crop.Size;
        float scale = Math.Min(screen.X / turned.X, screen.Y / turned.Y);
        // mirroring is meant as seen on screen; the scale works on the picture before it is turned
        var flip = sideways ? new Vector2(Mirror.Y, Mirror.X) : Mirror;
        view.Transform = Transform2D.Identity.Scaled(flip * scale).Rotated(Mathf.DegToRad(-rot)).Translated(screen / 2);
        // guides and zones describe the whole frame, so they are hidden while magnified
        pictureSize = turned * scale;
        guides.Show(zoom == 0 && view.Visible ? new Rect2((screen - pictureSize) / 2, pictureSize) : null);
        // where the middle of the picture is, then the spot relative to it
        var middle = zoom == 0 ? whole / 2
            : digital ? (crop.GetCenter() * whole / tex)
            : headerCenter.X > 0 ? headerCenter : ClampView(look);
        var offset = (point - middle) / area;
        box.Visible = Math.Abs(offset.X) <= 0.5f && Math.Abs(offset.Y) <= 0.5f;
        // While panning, camera frames lag behind: place the box by where the view
        // is heading, so that it does not wobble around the centre
        if (panned && zoom > 0) offset = (point - ClampView(look)) / area;
        box.Position = offset * crop.Size;
        Rect2? frame = box.Visible ? box.GetGlobalTransform() * new Rect2(-30, -24, 60, 48) : null;
        if (marks.Visible) marks.Avoid(frame);
        marks.Range = cam.FocusRange;
        marks.LensAt = cam.LensPosition;
        Vector2? Project(Vector2 p)
        {
            var o = (p - middle) / area;
            return Math.Abs(o.X) <= 0.5f && Math.Abs(o.Y) <= 0.5f ? view.ToGlobal(o * crop.Size) : null;
        }
        marks.Place(Project);
        if (testing) PlaceSpots(Project);
    }
}
