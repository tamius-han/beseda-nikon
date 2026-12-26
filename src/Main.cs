using Godot;
using System;
using System.Buffers.Binary;

public partial class Main : Node2D
{
    Camera cam;
    Sprite2D view;
    Line2D box;
    Label hud;
    Menu menu;
    QuitDialog quit;
    SideMenu side;
    FocusMarks marks;
    bool measuring;
    int lastFocusMode = -1;
    bool stacking;
    InfoOverlay info;
    Histogram histogram;
    ShaderMaterial zebra;
    readonly Bindings binds = new();
    DesktopWarning warning;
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
        quit = GetNode<QuitDialog>("UI/QuitDialog");
        warning = GetNode<DesktopWarning>("UI/DesktopWarning");
        T Add<T>(string scene) where T : Node
        {
            var node = GD.Load<PackedScene>(scene).Instantiate<T>();
            GetNode("UI").AddChild(node);
            GetNode("UI").MoveChild(node, 1); // below the dialogs
            return node;
        }
        info = Add<InfoOverlay>("res://src/InfoOverlay.tscn");
        side = Add<SideMenu>("res://src/SideMenu.tscn");
        side.Load(binds);
        marks = Add<FocusMarks>("res://src/FocusMarks.tscn");
        side.SetPositions = EnterPositions;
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
        int saved = side.Get("rotation", -1);
        forced = saved == -1 ? null : saved;
        GetNode("UI").AddChild(histogram = new Histogram { Position = new Vector2(12, 500) });
        view.Material = zebra = new ShaderMaterial { Shader = GD.Load<Shader>("res://src/zebra.gdshader") };
        ApplySettings();
        GetTree().AutoAcceptQuit = false; // ask first when the window is closed
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) quit.Open();
    }

    public override void _ExitTree() => cam.Stop();

    // Desktop layout sends a key along with the button (B + Esc, A + Enter),
    // or on a Steam Deck only the key.
    void DetectDesktopMode(InputEvent e)
    {
        ulong now = Time.GetTicksMsec();
        if (e is InputEventJoypadButton { Pressed: true }) { padAt = now; padSeen = true; }
        else if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.Enter }) keyAt = now;
        else return;
        bool twin = padAt > 0 && keyAt > 0 && Math.Abs((long)padAt - (long)keyAt) < 100;
        bool keysOnly = !padSeen && OS.GetDistributionName() == "SteamOS";
        if (twin || keysOnly)
        {
            quit.Hide(); // Esc from the B button may just have opened it
            warning.Warn();
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        DetectDesktopMode(e);
        int padCode = binds.PadCode(e), keyCode = Bindings.KeyCode(e);
        if (side.Listening) { side.Capture(padCode, keyCode); return; }
        string a = binds.Action(padCode, keyCode);
        if (side.Visible && padCode == (int)JoyButton.DpadLeft && !quit.Visible && !warning.Visible) { side.Back(); return; }
        if (padCode >= 0 || keyCode >= 0) GD.Print($"{Time.GetTicksMsec()} {e.AsText()} -> {a}");
        if (warning.Visible)
        {
            if (a is "shoot" or "center" or "quit" || keyCode == (int)Key.Enter) warning.Dismiss();
            return;
        }
        if (marks.Visible && !menu.Visible && !quit.Visible)
        {
            if (e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.DpadUp } or InputEventKey { Pressed: true, Keycode: Key.Up }) { marks.Select(-1); GoToSelected(); }
            if (e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.DpadDown } or InputEventKey { Pressed: true, Keycode: Key.Down }) { marks.Select(1); GoToSelected(); }
            if (e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.DpadLeft } or InputEventKey { Pressed: true, Keycode: Key.Left }) { marks.SelectAlongBar(-1); GoToSelected(); }
            if (e is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.DpadRight } or InputEventKey { Pressed: true, Keycode: Key.Right }) { marks.SelectAlongBar(1); GoToSelected(); }
        }

        // one physical press can arrive as a burst, or as both a button and a key
        if (a != null)
        {
            ulong now = Time.GetTicksMsec();
            bool repeat = lastSeen.TryGetValue(a, out var before) && now - before < 200;
            repeat |= a is "quit" or "menu" && lastSeen.TryGetValue("center", out var b) && now - b < 200;
            lastSeen[a] = now;
            if (repeat) return;
        }
        if (quit.Visible) { quit.Handle(e, a); return; }
        if (a == "quit") { quit.Open(); return; }
        if (stacking)
        {
            if (a == "center") cam.CancelStack = true;
            return;
        }
        if (a == "menu")
        {
            if (side.Visible) side.Toggle();
            menu.Toggle();
            return;
        }
        if (a == "side")
        {
            if (marks.Visible) return;
            if (menu.Visible) menu.Toggle();
            side.Toggle();
            return;
        }
        if (side.Visible)
        {
            if (a == "shoot") side.Change(1);
            if (a == "center") side.Back();
            return;
        }
        if (marks.Visible && !menu.Visible)
        {
            if (a == "shoot") { SavePosition(); return; }
            if (a == "auto") { marks.Delete(); return; }
            if (a == "center")
            {
                marks.Back();
                if (!marks.Visible) side.ShowAutomation();
                return;
            }
        }
        if (menu.Visible && a == "center") { menu.Toggle(); return; }
        if (a == "auto")
        {
            if (menu.Visible) menu.Auto();
            else ToggleLock();
        }
        if (a == "shoot")
        {
            cam.Commands.Enqueue((a, []));
            if (menu.ResetAfterShot) { zoom = 0; point = look = whole / 2; }
            lastSent = -Vector2.One;
            cam.Commands.Enqueue(("zoom", [(uint)zoom])); // the camera may drop zoom on capture
        }
        if (a == "af" && ManualFocus) cam.Message = "R2 is off in manual focus mode: use L4";
        else if (a == "af")
        {
            SendPoint(point);
            cam.Commands.Enqueue((a, []));
            if (zoom > 0) SendPoint(look);
        }
        if (a == "rotate")
        {
            forced = forced switch { null => 0, 0 => 90, 90 => -90, _ => null };
            side.Store("rotation", forced ?? -1); // -1 = auto
        }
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

    bool ManualFocus => side.Get("focusMode", 0) == 1;

    void EnterPositions()
    {
        side.Toggle();
        marks.Manual = ManualFocus;
        marks.Enter();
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

    // recall the selected position
    void GoToSelected()
    {
        var mark = marks.Current;
        if (mark == null || stacking || cam.Status != "") return;
        if (ManualFocus) { cam.Goal = mark.Steps; return; }
        point = look = mark.Point;
        zoom = mark.Zoom;
        headerArea = Vector2.Zero;
        lastSent = point; // the camera thread places the point itself
        cam.Commands.Enqueue(("recall", [(uint)point.X, (uint)point.Y, AreaOf(zoom)]));
    }

    // width of the camera's zoom area for a zoom level, 0 = whole frame
    uint AreaOf(int level) =>
        level > 0 && level <= cam.ZoomWidths.Length ? cam.ZoomWidths[level - 1] : 0;

    void SavePosition()
    {
        if (cam.Status != "" || cam.Driving || cam.Goal >= 0) return;
        if (!ManualFocus) marks.Add(point, -1, zoom);
        else if (cam.LensPosition >= 0) marks.Add(point, cam.LensPosition, zoom);
        else cam.Message = "lens position unknown: leave this mode and enter it again";
    }

    void StartStack()
    {
        if (cam.Status != "" || cam.Driving) return; // not connected, or lens busy
        if (!ManualFocus)
        {
            var spots = new System.Collections.Generic.List<uint>
                { (uint)side.Get("shotOrder", 0), (uint)whole.X, (uint)whole.Y };
            foreach (var m in marks.Marks)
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
        cam.Moved = cam.Shot = 0;
        cam.CancelStack = cam.StackFailed = false;
        cam.Stacking = stacking = true;
        cam.Commands.Enqueue(("stack", moves));
    }

    // move the lens through the positions, in the order they were saved
    void StartPlay()
    {
        if (cam.Status != "" || cam.Driving) return;
        var args = new System.Collections.Generic.List<uint>
        {
            (uint)side.Get("playEase", 1), (uint)side.Get("playMoveMs", 5000), (uint)side.Get("playHoldMs", 2000)
        };
        foreach (var mark in marks.Marks) args.Add(unchecked((uint)mark.Steps));
        side.Toggle();
        cam.Moved = 0;
        cam.CancelStack = cam.StackFailed = false;
        cam.Stacking = stacking = true;
        cam.Commands.Enqueue(("play", args.ToArray()));
    }

    void FinishStack()
    {
        stacking = false;
        bracketing = false; // lens position no longer known
        cam.Commands.Enqueue(("zoom", [(uint)zoom]));
        lastSent = -Vector2.One;
        if (!measuring) side.ShowAutomation();
        measuring = false;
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
        hud.Visible = text != "";
        hud.Size = Vector2.Zero; // shrink to the text
        hud.Position = new Vector2((GetViewportRect().Size.X - hud.Size.X) / 2, 80);
        if (Input.IsKeyPressed(Key.F9) && !dumpHeld) cam.Commands.Enqueue(("dump", []));
        dumpHeld = Input.IsKeyPressed(Key.F9);
    }
    bool dumpHeld;

    void ApplySettings()
    {
        // positions saved in one focus mode mean nothing in the other
        if (marks != null && lastFocusMode >= 0 && lastFocusMode != side.Get("focusMode", 0)) marks.Marks.Clear();
        lastFocusMode = side.Get("focusMode", 0);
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

    // Left stick: move the view; the spot moves only once it reaches an edge
    void Pan(Vector2 by)
    {
        var moved = ClampView(look + by);
        point += by - (moved - look); // whatever the view could not move
        look = moved;
        Vector2 half = Area() / 2, margin = Area() * 0.1f;
        var lo = look - half;
        var hi = look + half;
        point.X = Math.Clamp(point.X, lo.X <= 1 ? 0 : lo.X + margin.X, hi.X >= whole.X - 1 ? whole.X - 1 : hi.X - margin.X);
        point.Y = Math.Clamp(point.Y, lo.Y <= 1 ? 0 : lo.Y + margin.Y, hi.Y >= whole.Y - 1 ? whole.Y - 1 : hi.Y - margin.Y);
    }

    // Right stick: move the spot; the view follows when it gets near an edge
    void MoveSpot(Vector2 by)
    {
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
        var f = cam.Latest;
        view.Visible = f != null;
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
        if (forced != null) rot = forced.Value;
        else if (shown != null && view.Texture != null) ReadHeader(shown.Header, view.Texture.GetWidth(), view.Texture.GetHeight());

        if (menu.Visible && !quit.Visible) menu.Step(delta);
        if (side.Visible && !quit.Visible) side.Step(delta);
        if (stacking && !cam.Stacking) FinishStack();
        var free = GetViewportRect().Size - new Vector2(256 + 12, 100 + 12);
        int corner = side.Get("histogramCorner", 0);
        // on the same edge as the info bar, step past it
        bool shared = side.Get("info", 1) == 1 && (corner >= 2) == (side.Get("overlayTop", 0) == 1);
        float clear = shared ? info.Block + side.Get("overlayPad", side.Get("overlaySize", 32) / 2) : 0;
        histogram.Position = new Vector2(corner % 2 == 0 ? free.X : 12,
            corner < 2 ? Math.Min(free.Y, GetViewportRect().Size.Y - clear - 112) : Math.Max(60, clear + 12));
        info.Visible = !menu.Visible && side.Get("info", 1) == 1;
        int textSize = side.Get("overlaySize", 32);
        bool top = side.Get("overlayTop", 0) == 1;
        info.Update(cam, zoom, rot, forced == null, textSize, top, side.Get("overlayPad", textSize / 2), cam.AeLocked);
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
        if (marks.Visible && listKeys) pan = Vector2.Zero;

        // L4 (or M) held: left stick up/down drives the lens instead of panning
        bool l4 = false, shift = Input.IsKeyPressed(Key.Shift);
        float leftY = 0;
        bool focusing = !side.Visible && !stacking && (binds.Held("mf") || shift);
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
            if (push > 0 && !quit.Visible && cam.Commands.IsEmpty && !cam.Driving)
            {
                uint step = (uint)(5 + 395 * push * push * push); // fine near centre, fast at full tilt
                cam.Driving = true;
                cam.Commands.Enqueue(("mf", [drive < 0 ? 2u : 1u, step]));
            }
            pan = Vector2.Zero;
        }
        sinceSend += delta;
        if (havePoint && !quit.Visible && !side.Visible && !stacking)
        {
            Vector2 Turn(Vector2 m) => rot switch { 90 => new(-m.Y, m.X), -90 => new(m.Y, -m.X), _ => m };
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
        var turned = rot == 0 ? crop.Size : new Vector2(crop.Size.Y, crop.Size.X);
        float scale = Math.Min(screen.X / turned.X, screen.Y / turned.Y);
        view.Position = screen / 2;
        view.Scale = new Vector2(scale, scale);
        view.RotationDegrees = -rot;
        // where the middle of the picture is, then the spot relative to it
        var middle = zoom == 0 ? whole / 2
            : digital ? (crop.GetCenter() * whole / tex)
            : headerCenter.X > 0 ? headerCenter : ClampView(look);
        var offset = (point - middle) / area;
        box.Visible = Math.Abs(offset.X) <= 0.5f && Math.Abs(offset.Y) <= 0.5f;
        box.Position = offset * crop.Size;
        marks.Range = cam.FocusRange;
        marks.LensAt = cam.LensPosition;
        marks.Place(p =>
        {
            var o = (p - middle) / area;
            return Math.Abs(o.X) <= 0.5f && Math.Abs(o.Y) <= 0.5f ? view.ToGlobal(o * crop.Size) : (Vector2?)null;
        });
    }
}
