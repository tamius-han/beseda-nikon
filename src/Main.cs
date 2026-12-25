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
        string a = e switch
        {
            InputEventJoypadButton { Pressed: true } j => j.ButtonIndex switch
            {
                JoyButton.A => "shoot", JoyButton.X => "auto", JoyButton.Y => "rotate", JoyButton.B => "center",
                JoyButton.RightShoulder => "in", JoyButton.LeftShoulder => "out", JoyButton.Start => "quit", _ => null
            },
            InputEventKey { Pressed: true, Echo: false } k => k.Keycode switch
            {
                Key.Space => "shoot", Key.F => "af", Key.X => "auto", Key.R => "rotate", Key.C => "center",
                Key.Tab => "menu", Key.Equal => "in", Key.Minus => "out", Key.Escape => "quit", _ => null
            },
            _ => null
        };
        if (e is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft } t)
        {
            if (t.AxisValue > 0.6f && !l2Held) { l2Held = true; a = "menu"; }
            else if (t.AxisValue < 0.3f) l2Held = false;
        }
        if (e is InputEventJoypadMotion { Axis: JoyAxis.TriggerRight } r)
        {
            if (r.AxisValue > 0.6f && !r2Held) { r2Held = true; a = "af"; }
            else if (r.AxisValue < 0.3f) r2Held = false;
        }
        if (e is InputEventKey { Pressed: true, Echo: false } or InputEventJoypadButton { Pressed: true })
            GD.Print($"{Time.GetTicksMsec()} {e.AsText()} -> {a}");

        if (warning.Visible)
        {
            if (a is "shoot" or "center" or "quit" || e is InputEventKey { Pressed: true, Keycode: Key.Enter }) warning.Dismiss();
            return;
        }

        // one physical press can arrive as a burst, or as both a button and a key
        if (a != null)
        {
            ulong now = Time.GetTicksMsec();
            bool repeat = lastSeen.TryGetValue(a, out var before) && now - before < 200;
            // B may also send Esc: do not let that reopen something just closed
            repeat |= a is "quit" or "menu" && lastSeen.TryGetValue("center", out var b) && now - b < 200;
            lastSeen[a] = now;
            if (repeat) return;
        }
        if (quit.Visible) { quit.Handle(e, a); return; }
        if (a == "menu") menu.Toggle();
        if (a == "center" && menu.Visible) { menu.Toggle(); return; }
        if (a == "auto" && menu.Visible) menu.Auto();
        if (a == "quit") { quit.Open(); return; }
        if (a == "shoot") cam.Commands.Enqueue((a, []));
        if (a == "af")
        {
            // focus on the spot, then put the camera's view back
            SendPoint(point);
            cam.Commands.Enqueue((a, []));
            if (zoom > 0) SendPoint(look);
        }
        if (a == "shoot")
        {
            if (menu.ResetAfterShot) { zoom = 0; point = look = whole / 2; }
            lastSent = -Vector2.One;
            cam.Commands.Enqueue(("zoom", [(uint)zoom])); // the camera may drop zoom on capture
        }
        if (a == "rotate") forced = forced switch { null => 0, 0 => 90, 90 => -90, _ => null };
        if (a == "center") point = look = whole / 2;
        if (a is "in" or "out")
        {
            zoom = Math.Clamp(zoom + (a == "in" ? 1 : -1), 0, cam.ZoomWidths.Length > 0 ? cam.ZoomWidths.Length : 5);
            cam.Commands.Enqueue(("zoom", [(uint)zoom]));
            look = point; // zoom in on the focus spot
            headerArea = Vector2.Zero;
            lastSent = -Vector2.One;
        }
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
                shown = f;
            }
        }
        if (forced != null) rot = forced.Value;
        else if (shown != null && view.Texture != null) ReadHeader(shown.Header, view.Texture.GetWidth(), view.Texture.GetHeight());

        if (menu.Visible && !quit.Visible) menu.Step(delta);
        var pan = menu.Visible ? Vector2.Zero : Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down");
        float Axis(Key minus, Key plus) => (Input.IsKeyPressed(plus) ? 1 : 0) - (Input.IsKeyPressed(minus) ? 1 : 0);
        var spot = new Vector2(Axis(Key.A, Key.D), Axis(Key.W, Key.S));
        foreach (int pad in Input.GetConnectedJoypads())
        {
            var right = new Vector2(Input.GetJoyAxis(pad, JoyAxis.RightX), Input.GetJoyAxis(pad, JoyAxis.RightY));
            if (right.Length() > 0.15f) spot += right;
        }
        // L4 (or M) held: left stick up/down drives the lens instead of panning
        bool l4 = false, shift = Input.IsKeyPressed(Key.Shift);
        float leftY = 0;
        bool focusing = Input.IsKeyPressed(Key.M) || shift;
        foreach (int pad in Input.GetConnectedJoypads())
            {
            l4 |= Input.IsJoyButtonPressed(pad, JoyButton.Paddle2);
            float y = Input.GetJoyAxis(pad, JoyAxis.LeftY);
            if (Math.Abs(y) > 0.15f && Math.Abs(y) > Math.Abs(leftY)) leftY = y;
        }
        focusing |= l4;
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
        if (havePoint && !quit.Visible)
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
        hud.Text = cam.Status != "" ? cam.Status : $"zoom {zoom}{(zoom == 0 ? "" : cam.ZoomOk ? " (camera)" : " (digital)")}  {view.Texture?.GetWidth()}x{view.Texture?.GetHeight()}  rot {rot} ({(forced == null ? "auto" : "manual")})  L4:{(l4 ? "ON" : "off")} Shift:{(shift ? "ON" : "off")}  {cam.Message}";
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
    }
}
