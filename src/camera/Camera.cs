using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;

public record Frame(byte[] Header, byte[] Jpeg);
public record Prop(int Size, uint Current, uint[] Values, bool Writable = true);

public partial class Camera
{
    public volatile Frame Latest;
    public volatile string Status = "Connecting...";
    public volatile bool ZoomOk = true;
    public readonly ConcurrentQueue<(string name, uint[] args)> Commands = new();
    public readonly ConcurrentDictionary<ushort, Prop> Props = new();
    public volatile bool MenuOpen;
    volatile string message = "";
    public volatile int MessageCount; // so a repeated error shows again
    public string Message
    {
        get => message;
        set { if (value != "") { message = value; MessageCount++; } }
    }

    // false when the camera reports it read-only, or the exposure mode owns it
    public bool Editable(ushort code)
    {
        if (!Props.TryGetValue(code, out var p)) return true;
        uint mode = Props.TryGetValue(0x500E, out var m) ? m.Current : 0;
        return p.Writable && !refused.ContainsKey(code) && !(code == 0x5007 && mode is 2 or 4) && !(code == 0xD100 && mode is 2 or 3);
    }
    public volatile uint[] ZoomWidths = []; // widest crop first
    public volatile bool Driving; // lens is moving
    public volatile bool Stacking, CancelStack, StackFailed;
    // steps from the lens's near limit; -1 = unknown (autofocus moved the lens)
    public volatile int LensPosition = -1;
    public volatile int Goal = -1;   // position to drive to, -1 = none
    public volatile int FocusRange;  // steps from near to far limit, 0 = unknown
    int mfMove;
    int zoomWanted = -1; // zoom area not yet accepted by the camera
    long zoomDeadline, zoomRetryAt;
    public volatile int Moved, Shot; // lens steps and photos of the running stack
    int[] path; // timed sequence: target positions, relative to where it started
    int leg;
    long legStart, holdStart, moveMs, holdMs;
    bool ease;
    long nextRefresh;
    volatile bool running = true;
    readonly string mode; // "auto", "usb", "scan" or an IP
    readonly Thread thread;
    ITransport io;

    public Camera(string mode)
    {
        this.mode = mode;
        thread = new Thread(Run) { IsBackground = true };
        thread.Start();
    }

    public void Stop() { running = false; thread.Join(3000); }

    byte[] Call(ushort op, params uint[] args)
    {
        var (code, data) = io.Transact(op, args);
        if (code != 0x2001) throw new InvalidDataException($"camera returned 0x{code:X4}");
        return data;
    }

    void Ready()
    {
        for (int i = 0; i < 100 && io.Transact(0x90C8, []).code == 0x2019; i++) Thread.Sleep(50);
    }

    ITransport Connect()
    {
        if (mode is not ("auto" or "usb" or "scan")) return new WiFi(mode);
        string error = "No camera found on the network";
        if (mode != "scan")
        {
            try { return new Usb(); }
            catch (Exception e) when (mode == "auto") { error = e.Message; }
        }
        Status = "Scanning network...";
        foreach (var host in WiFi.Scan())
        {
            try { return new WiFi(host); }
            catch (Exception e) { error = $"{host}: {e.Message}"; }
        }
        throw new IOException(error);
    }

    void Run()
    {
        while (running)
        {
            try { Session(); }
            catch (Exception e) { Latest = null; Status = e.Message + " - retrying"; Thread.Sleep(2000); }
        }
    }

    void Session()
    {
        using var t = io = Connect();
        try
        {
            var open = io.Transact(0x1002, [1]).code;
            if (open != 0x2001 && open != 0x201E) Call(0x1002, 1);
            io.Transact(0x90C2, [1]); // remote mode
            io.Transact(0x1016, [0xD1AC], [3]); // live view size: XGA, the largest
            ReadModel();
            calibrationFor = null;
            Ready();
            Call(0x9201);             // start live view
            Ready();
            io.Transact(0x1016, [0xD1B0], [1]); // ExposureDisplayStatus: preview shows the settings
            Ready();
            // LiveViewZoomArea: width of the area the camera sends, 0 = whole frame
            ZoomWidths = ReadProp(0xD1BD)?.Values.Where(v => v > 0).OrderByDescending(v => v).ToArray() ?? [];
            Status = "";
            Driving = false;
            zoomWanted = -1; ZoomOk = true;
            Goal = -1; FocusRange = 0; LensPosition = -1;
            pending.Clear(); inFlight.Clear(); refused.Clear(); lastMode = 0; watch = default;
            pinned = false; // apply again; userFocus survives a lost connection
            if (Stacking) EndPlay("connection lost", true);
            DropJobs(); // never resume a deletion on what may be another card
            bool browsing = false; // live view is stopped meanwhile
            while (running)
            {
                while (Commands.TryDequeue(out var c)) { SyncFocusArea(); Execute(c.name, c.args); }
                SyncFocusArea();
                if (Driving)
                {
                    var rc = io.Transact(0x90C8, []).code; // ask once, don't wait
                    if (rc != 0x2019)
                    {
                        Driving = false;
                        readyAt = Environment.TickCount64 + Math.Max(0, pauseAfterMove);
                        // keep the position up to date after a manual focus move
                        if (rc == 0xA00C) LensPosition = mfMove < 0 ? 0 : FocusRange > 0 ? FocusRange : -1;
                        else if (mfMove != 0 && LensPosition >= 0) LensPosition = Math.Max(0, LensPosition + mfMove);
                        mfMove = 0;
                        if (rc != 0x2001) Goal = -1;
                        if (path != null && rc != 0x2001) EndPlay("sequence stopped: focus hit its limit", true);
                        Message = rc == 0x2001 ? "" : rc == 0xA00C ? "focus is at its limit" : $"manual focus: 0x{rc:X4}";
                    }
                }
                if (Environment.TickCount64 > nextRefresh) Refresh(); // also keeps the link alive
                if (!Jobs.IsEmpty) JobStep();
                var gallery = Gallery;
                if (gallery != null != browsing)
                {
                    Ready();
                    if (gallery != null) { io.Transact(0x9202, []); Latest = null; }
                    else Call(0x9201);
                    Ready();
                    browsing = gallery != null;
                }
                if (gallery != null) { BrowseStep(gallery); continue; }
                if (path != null) TickPlay();
                if (zoomWanted >= 0) ApplyZoom();
                if (Goal >= 0 && !Driving) SeekGoal();
                if (pending.Count > 0) Verify();
                var (code, data) = io.Transact(0x9203, []);
                if (code == 0x2019) { Thread.Sleep(30); continue; }
                if (code != 0x2001) throw new InvalidDataException($"live view 0x{code:X4}");
                int start = data.AsSpan().IndexOf(new byte[] { 0xFF, 0xD8, 0xFF });
                if (start >= 0) Latest = new Frame(data[..start], data[start..]);
            }
        }
        finally
        {
            try { if (AeLocked) Unlock(); } catch { AeLocked = false; }
            try { RestoreFocusArea(); } catch { }
            try { io.Transact(0x9202, []); io.Transact(0x1003, []); } catch { }
        }
    }

    void Execute(string name, uint[] a)
    {
        if (name == "point") io.Transact(0x9205, a);
        else if (name == "af")
        {
            try { if (WantPinpoint) UsePinpoint(); }
            catch (InvalidDataException e) { Message = $"pinpoint focus: {e.Message}"; return; }
            LensPosition = -1; Goal = -1; heading = 0; io.Transact(0x90C1, []); Ready();
        }
        else if (name == "shoot") { io.Transact(0x9207, [0xFFFFFFFF, 0]); Ready(); }
        else if (name == "zoom") // a[0] = level, 0 = whole frame
        {
            var widths = ZoomWidths;
            if (widths.Length == 0) { ZoomOk = false; Message = "camera offers no zoom"; return; }
            var value = a[0] == 0 ? (ushort)0 : (ushort)widths[Math.Min((int)a[0], widths.Length) - 1];
            // only noted here: ApplyZoom() sends it between frames until accepted
            zoomWanted = value;
            zoomDeadline = Environment.TickCount64 + 5000;
        }
        else if (name == "mf") // MfDrive: a = direction (1 nearer, 2 farther), step size
        {
            Goal = -1; // manual focus wins
            var rc = io.Transact(0x9204, a).code;
            Driving = rc == 0x2001;
            if (Driving) { heading = a[0] == 1 ? -1 : 1; endReached = 0; }
            mfMove = Driving ? (a[0] == 1 ? -(int)a[1] : (int)a[1]) : 0;
            if (!Driving) Message = $"manual focus refused (0x{rc:X4})";
        }
        else if (name == "stack") Stack(a);
        else if (name == "range") MeasureRange();
        else if (name == "measure") MeasurePosition(a[0] == 1);
        else if (name == "reliability") ReliabilityTest((int)a[0], a[1] == 1, a[2..]);
        else if (name == "reload_calibration") calibrationFor = null;
        else if (name == "recall") Recall(a);
        else if (name == "distances") MeasureDistances(a);
        else if (name == "afshoot") AutofocusShoot(a);
        else if (name == "bracket") Bracket(a);
        else if (name == "dump") Dump();
        else if (name == "lock") ToggleExposureLock();
        else if (name == "play") // a = ease, move ms, hold ms, targets...
        {
            ease = a[0] == 1;
            (moveMs, holdMs) = (a[1], a[2]);
            try
            {
                MoveTo((int)a[3]);
                path = a.Skip(3).Select(v => (int)v - LensPosition).ToArray();
            }
            catch (InvalidDataException e) { EndPlay(e.Message, true); return; }
            leg = 0;
            holdStart = -1;
        }
        else if (name == "set") Apply((ushort)a[0], a[1], (int)a[2], a[3]);
    }

    void Write(ushort prop, uint value, int size)
    {
        var data = BitConverter.GetBytes(value)[..size];
        ushort rc = 0x2019;
        for (int i = 0; i < 50 && rc == 0x2019; i++)
        {
            rc = io.Transact(0x1016, [prop], data).code;
            if (rc == 0x2019) Thread.Sleep(100);
        }
        if (rc != 0x2001) throw new InvalidDataException($"camera refused setting (0x{rc:X4})");
        Ready();
    }

    // a = property, size, value to restore, then one value per photo
    void Bracket(uint[] a)
    {
        ushort prop = (ushort)a[0];
        int size = (int)a[1], count = a.Length - 3;
        try
        {
            for (int i = 0; i < count && !CancelStack; i++)
            {
                Message = $"exposure {i + 1}/{count}   (B stops)";
                Write(prop, a[i + 3], size);
                Do(0x9207, 0xFFFFFFFF, 0);
                Shot = i + 1;
            }
            Message = $"{Shot}/{count} photos taken";
        }
        catch (InvalidDataException e) { Message = $"stopped: {e.Message}"; StackFailed = true; }
        finally
        {
            try { Write(prop, a[2], size); }
            catch (InvalidDataException) { Message = "could not restore the exposure setting"; }
            Stacking = false;
        }
    }

    public volatile bool AeLocked;
    uint autoIsoBefore, modeBefore;

    // Freeze ISO, shutter and aperture at their current values. Only mode M holds
    // all three, so other modes are switched to M while locked.
    void ToggleExposureLock()
    {
        if (AeLocked) { Unlock(); return; }
        Prop iso = ReadProp(0x500F), shutter = ReadProp(0xD100), aperture = ReadProp(0x5007),
             mode = ReadProp(0x500E), auto = ReadProp(0xD054);
        if (iso == null || shutter == null || aperture == null || mode == null || auto == null)
        {
            Message = "exposure lock: could not read the exposure";
            return;
        }
        (autoIsoBefore, modeBefore) = (auto.Current, mode.Current);
        // with auto ISO on, 500F is only the set value: lock the one in use (D0B5)
        uint lockIso = iso.Current;
        if (auto.Current == 1 && ReadProp(0xD0B5) is { } used)
            lockIso = iso.Values.Length == 0 ? used.Current
                : iso.Values.MinBy(v => Math.Abs(Math.Log2(v / (double)used.Current)));
        try
        {
            if (modeBefore != 1) Write(0x500E, 1, mode.Size);
            Write(0xD054, 0, auto.Size);
            Write(0x500F, lockIso, iso.Size);
            Write(0xD100, shutter.Current, shutter.Size);
            Write(0x5007, aperture.Current, aperture.Size);
            AeLocked = true;
            Message = "";
        }
        catch (InvalidDataException)
        {
            Unlock(); // never leave it half locked
            Message = "camera refused the lock: set the mode dial to M";
        }
        nextRefresh = 0;
    }

    void Unlock()
    {
        AeLocked = false;
        foreach (var (prop, value) in new (ushort, uint)[] { (0xD054, autoIsoBefore), (0x500E, modeBefore) })
        {
            try
            {
                if (ReadProp(prop) is { } p && p.Current != value) Write(prop, value, p.Size);
            }
            catch (InvalidDataException) { Message = "could not restore all exposure settings"; }
        }
        nextRefresh = 0;
    }

    readonly System.Collections.Generic.Dictionary<string, string> lastDump = new();

    // Writes what changed since the previous call (everything, the first time):
    // every property, and every byte of the live view header
    void Dump()
    {
        var now = new System.Collections.Generic.Dictionary<string, string>();
        var (rc, codes) = io.Transact(0x90CA, []); // vendor property codes
        var props = Enumerable.Range(0x5001, 0x1F).ToList();
        if (rc == 0x2001 && codes.Length >= 4)
            for (int i = 4; i + 1 < codes.Length; i += 2) props.Add(BitConverter.ToUInt16(codes, i));
        foreach (var code in props.Distinct())
        {
            var (ok, value) = io.Transact(0x1015, [(uint)code]); // GetDevicePropValue
            if (ok == 0x2001) now[$"prop {code:X4}"] = Convert.ToHexString(value);
        }
        var header = Latest?.Header ?? [];
        for (int i = 0; i < header.Length; i++) now[$"header {i:D4}"] = header[i].ToString("X2");

        var changed = now.Where(p => !lastDump.TryGetValue(p.Key, out var old) || old != p.Value)
            .Select(p => $"{p.Key} = {p.Value}").ToArray();
        foreach (var (key, value) in now) lastDump[key] = value;
        var path = Godot.ProjectSettings.GlobalizePath("user://camera-dump.txt");
        File.AppendAllText(path, $"--- {DateTime.Now:T}: {changed.Length} changed\n{string.Join("\n", changed)}\n");
        Message = $"logged {changed.Length} values to {path}";
    }

    const ushort Aperture = 0x5007;
    readonly ConcurrentDictionary<ushort, bool> refused = new(), inFlight = new();
    // camera thread only: changes not yet confirmed
    readonly System.Collections.Generic.Dictionary<ushort, (uint wanted, uint old, int size, long start)> pending = new();
    (uint old, long until) watch; // aperture can also snap back a little later
    uint lastMode;

    // Send a change without waiting for it; Verify() checks it between frames
    void Apply(ushort prop, uint value, int size, uint old)
    {
        var data = BitConverter.GetBytes(value)[..size];
        ushort rc = 0x2019;
        for (int i = 0; i < 5 && rc == 0x2019; i++)
        {
            rc = io.Transact(0x1016, [prop], data).code;
            if (rc == 0x2019) Thread.Sleep(30);
        }
        pending[prop] = (value, old, size, Environment.TickCount64);
        if (rc != 0x2001) Reject(prop, $"camera refused (0x{rc:X4}), check the mode dial");
    }

    void Verify()
    {
        foreach (var (prop, change) in pending.ToArray())
        {
            long age = Environment.TickCount64 - change.start;
            var state = io.Transact(0x90C8, []).code;
            var now = state == 0x2019 ? null : ReadProp(prop);
            if (state == 0x2001 && now?.Current == change.wanted)
            {
                pending.Remove(prop);
                inFlight.TryRemove(prop, out _);
                if (prop == Aperture) watch = (change.old, Environment.TickCount64 + 10_000);
            }
            else if (age > 1000 || (age > 300 && now?.Current == change.old))
                Reject(prop, prop == Aperture ? "aperture is fixed by the lens" : "camera did not accept the change");
        }
    }

    // put the old value back, on screen and on the camera
    void Reject(ushort prop, string why)
    {
        var change = pending[prop];
        pending.Remove(prop);
        io.Transact(0x1016, [prop], BitConverter.GetBytes(change.old)[..change.size]);
        if (Props.TryGetValue(prop, out var p)) Props[prop] = p with { Current = change.old };
        if (prop == Aperture) refused[prop] = true; // until the exposure mode changes
        inFlight.TryRemove(prop, out _);
        Message = why;
    }

    void CheckAperture()
    {
        uint mode = Props.TryGetValue(0x500E, out var m) ? m.Current : 0;
        if (mode != lastMode) refused.Clear();
        lastMode = mode;
        if (Environment.TickCount64 < watch.until && Props.TryGetValue(Aperture, out var p) && p.Current == watch.old)
        {
            refused[Aperture] = true;
            watch = default;
            Message = "aperture is fixed by the lens";
        }
    }

    // Drive the lens (+ is farther) and wait. False when it ran into a limit.
    int endReached; // direction of the limit the last move ran into, 0 = none

    // Sent back to back, moves travel less than asked and counts do not repeat.
    // 200 ms after each is known to work; the reliability test finds how little is enough.
    const int SettlePause = 200;
    int pauseAfterMove = SettlePause; // from the calibration; -1 = no pause
    long readyAt; // earliest time for the next move of a timed sequence

    bool Drive(int by)
    {
        heading = Math.Sign(by);
        bool leavingLimit = endReached == -Math.Sign(by);
        endReached = 0;
        uint[] args = [by < 0 ? 1u : 2u, (uint)Math.Min(Math.Abs(by), 32767)];
        ushort rc = 0x2019;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 100 && rc == 0x2019; i++)
        {
            rc = io.Transact(0x9204, args).code;
            if (rc == 0x2019) Thread.Sleep(30);
        }
        int polls = 0;
        bool finished = rc != 0x2001;
        for (; polls < 500 && !finished; polls++)
        {
            var state = io.Transact(0x90C8, []).code;
            if (state != 0x2019) { rc = state; finished = true; }
            else Thread.Sleep(20);
        }
        if (!finished) rc = 0x2019; // still moving: not a completed move
        trace?.Add($"{phase},{by},0x{rc:X4},{clock.ElapsedMilliseconds},{polls},{(rc == 0xA00C && leavingLimit ? 1 : 0)},{pauseAfterMove}");
        moveCount++;
        pausedMs += Math.Max(0, pauseAfterMove);
        if (pauseAfterMove >= 0) Thread.Sleep(pauseAfterMove);
        if (rc == 0xA00C)
        {
            // The first move away from a limit is often answered with "end reached"
            // although the lens does move: the other end is a whole range away.
            if (leavingLimit) return true;
            endReached = Math.Sign(by);
            return false;
        }
        if (rc != 0x2001) throw new InvalidDataException($"lens drive failed (0x{rc:X4})");
        return true;
    }

    // drive to the near limit, which is position 0
    void Home()
    {
        Message = "finding the near limit...   (B stops)";
        for (int i = 0; i < 10; i++)
        {
            if (CancelStack) throw new InvalidDataException("cancelled");
            if (!Drive(-32767)) { LensPosition = 0; return; }
        }
        throw new InvalidDataException("lens did not report its limit");
    }


    void Grab()
    {
        var (code, data) = io.Transact(0x9203, []);
        int start = code == 0x2001 ? data.AsSpan().IndexOf(new byte[] { 0xFF, 0xD8, 0xFF }) : -1;
        if (start >= 0) Latest = new Frame(data[..start], data[start..]);
    }

    // Just after a photo the camera refuses zoom changes, so keep trying
    void ApplyZoom()
    {
        long now = Environment.TickCount64;
        if (now < zoomRetryAt) return;
        zoomRetryAt = now + 150;
        var rc = io.Transact(0x1016, [0xD1BD], BitConverter.GetBytes((ushort)zoomWanted)).code;
        // already zoomed all the way out counts as success
        if (rc == 0x2001 || (zoomWanted == 0 && ReadProp(0xD1BD)?.Current == 0))
        {
            ZoomOk = true;
            zoomWanted = -1;
        }
        else if (now > zoomDeadline)
        {
            if (zoomWanted != 0)
            {
                ZoomOk = false; // fall back to digital zoom
                Message = $"camera zoom refused (0x{rc:X4})";
            }
            zoomWanted = -1;
        }
    }

    void EndPlay(string message, bool failed)
    {
        path = null;
        Message = message;
        StackFailed = failed;
        Stacking = false;
    }

    // called once per live view frame, so the picture keeps updating
    void TickPlay()
    {
        if (CancelStack) { EndPlay("sequence stopped", false); return; }
        if (Driving) return;
        long now = Environment.TickCount64;
        if (now < readyAt) return; // the same pause between moves as everywhere else
        if (holdStart >= 0)
        {
            if (now - holdStart < holdMs) return;
            if (++leg == path.Length) { EndPlay("sequence finished", false); return; }
            legStart = now;
            holdStart = -1;
        }
        // the first leg goes straight to position 1; the others are timed
        double t = leg == 0 ? 1 : Math.Clamp((now - legStart) / (double)moveMs, 0, 1);
        double eased = ease ? t * t * (3 - 2 * t) : t;
        int from = leg == 0 ? 0 : path[leg - 1];
        int by = (int)Math.Round(from + (path[leg] - from) * eased) - Moved;
        Message = $"position {leg + 1}/{path.Length}   (B stops)";
        if (by == 0) { if (t >= 1) holdStart = now; return; }
        if (Math.Abs(by) < 4 && t < 1) return; // too small to be worth a command yet
        uint direction = by < 0 ? 1u : 2u;
        if (Backlash > 0 && heading != 0 && heading != Math.Sign(by))
        {
            // take up the slack first; these steps do not count as movement
            var taken = io.Transact(0x9204, [direction, (uint)Backlash]).code;
            if (taken != 0x2019) heading = Math.Sign(by);
            Driving = taken == 0x2001;
            return;
        }
        var rc = io.Transact(0x9204, [direction, (uint)Math.Abs(by)]).code;
        if (rc == 0x2001) { heading = Math.Sign(by); Moved += by; LensPosition += by; Driving = true; }
        else if (rc != 0x2019)
        {
            if (Math.Abs(by) < 4) holdStart = now; // the lens refuses tiny moves
            else EndPlay($"sequence stopped: camera returned 0x{rc:X4}", true);
        }
    }

    // start a command, then wait until the camera has finished it
    void Do(ushort op, params uint[] args)
    {
        ushort rc = 0x2019;
        for (int i = 0; i < 100 && rc == 0x2019; i++)
        {
            rc = io.Transact(op, args).code;
            if (rc == 0x2019) Thread.Sleep(100);
        }
        for (int i = 0; i < 600 && rc == 0x2001; i++) // up to a minute for long exposures
        {
            var state = io.Transact(0x90C8, []).code;
            if (state != 0x2019) { rc = state; break; }
            Thread.Sleep(100);
        }
        if (rc != 0x2001) throw new InvalidDataException(rc == 0xA00C ? "focus hit its limit" : $"camera returned 0x{rc:X4}");
    }

    // moves: signed lens steps before each photo (+ is farther)
    void Stack(uint[] moves)
    {
        bool done = false;
        try
        {
            for (int i = 0; i < moves.Length && !CancelStack; i++)
            {
                Message = $"photo {i + 1}/{moves.Length}   (B stops)";
                MoveTo((int)moves[i]);
                Thread.Sleep(300); // let vibration settle
                Do(0x9207, 0xFFFFFFFF, 0);
                Shot = i + 1;
            }
            done = true;
            Message = $"{Shot}/{moves.Length} photos taken";
        }
        catch (InvalidDataException e) { Message = $"stack stopped: {e.Message}"; }
        finally
        {
            StackFailed = !done;
            Stacking = false;
        }
    }

    public void Set(ushort code, uint value)
    {
        if (!Editable(code) || inFlight.ContainsKey(code) || !Props.TryGetValue(code, out var p)) return;
        inFlight[code] = true;
        Props[code] = p with { Current = value }; // optimistic; Refresh corrects it
        Commands.Enqueue(("set", [code, value, (uint)p.Size, p.Current]));
    }

    void Refresh()
    {
        // ISO, aperture, shutter, white balance, auto ISO, exposure mode
        foreach (ushort prop in new ushort[] { 0x500F, 0x5007, 0xD100, 0x5005, 0xD054, 0x500E, 0xD061, 0xD161, 0x5010, 0xD1B1, 0xD0B5, AfArea })
            if (ReadProp(prop) is { } p) Props[prop] = p;
        CheckAperture();
        LoadCalibration();
        nextRefresh = Environment.TickCount64 + 1000;
    }

    Prop ReadProp(ushort prop)
    {
            var (rc, d) = io.Transact(0x1014, [prop]); // GetDevicePropDesc
            if (rc != 0x2001 || d.Length < 6) return null;
            int type = BitConverter.ToUInt16(d, 2);
            int size = 1 << ((type - 1) / 2), at = 5;
            if (size > 4) return null;
            uint Next()
            {
                uint v = 0;
                for (int i = 0; i < size; i++) v |= (uint)d[at++] << (8 * i);
                return v;
            }
            Next(); // factory default
            var current = Next();
            var values = Array.Empty<uint>();
            int form = d[at++];
            if (form == 2)
            {
                int n = BitConverter.ToUInt16(d, at);
                at += 2;
                values = Enumerable.Range(0, n).Select(_ => Next()).ToArray();
            }
            else if (form == 1)
            {
                uint min = Next(), max = Next(), step = Math.Max(1, Next());
                values = Enumerable.Range(0, (int)Math.Min((max - min) / step + 1, 1000)).Select(i => min + (uint)i * step).ToArray();
            }
            return new Prop(size, current, values, d[4] != 0);
    }
}
