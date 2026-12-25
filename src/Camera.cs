using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;

public record Frame(byte[] Header, byte[] Jpeg);
public record Prop(int Size, uint Current, uint[] Values);

public class Camera
{
    public volatile Frame Latest;
    public volatile string Status = "Connecting...";
    public volatile bool ZoomOk = true;
    public readonly ConcurrentQueue<(string name, uint[] args)> Commands = new();
    public readonly ConcurrentDictionary<ushort, Prop> Props = new();
    public volatile bool MenuOpen;
    public volatile string Message = "";
    public volatile uint[] ZoomWidths = []; // widest crop first
    public volatile bool Driving; // lens is moving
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
            Ready();
            Call(0x9201);             // start live view
            Ready();
            // LiveViewZoomArea: width of the area the camera sends, 0 = whole frame
            ZoomWidths = ReadProp(0xD1BD)?.Values.Where(v => v > 0).OrderByDescending(v => v).ToArray() ?? [];
            Status = "";
            Driving = false;
            while (running)
            {
                while (Commands.TryDequeue(out var c)) Execute(c.name, c.args);
                if (Driving)
                {
                    var rc = io.Transact(0x90C8, []).code; // ask once, don't wait
                    if (rc != 0x2019)
                    {
                        Driving = false;
                        Message = rc == 0x2001 ? "" : rc == 0xA00C ? "focus is at its limit" : $"manual focus: 0x{rc:X4}";
                    }
                }
                if (MenuOpen && Environment.TickCount64 > nextRefresh) Refresh();
                var (code, data) = io.Transact(0x9203, []);
                if (code == 0x2019) { Thread.Sleep(30); continue; }
                if (code != 0x2001) throw new InvalidDataException($"live view 0x{code:X4}");
                int start = data.AsSpan().IndexOf(new byte[] { 0xFF, 0xD8, 0xFF });
                if (start >= 0) Latest = new Frame(data[..start], data[start..]);
            }
        }
        finally
        {
            try { io.Transact(0x9202, []); io.Transact(0x1003, []); } catch { }
        }
    }

    void Execute(string name, uint[] a)
    {
        if (name == "point") io.Transact(0x9205, a);
        else if (name == "af") { io.Transact(0x90C1, []); Ready(); }
        else if (name == "shoot") { io.Transact(0x9207, [0xFFFFFFFF, 0]); Ready(); }
        else if (name == "zoom") // a[0] = level, 0 = whole frame
        {
            var widths = ZoomWidths;
            if (widths.Length == 0) { ZoomOk = false; Message = "camera offers no zoom"; return; }
            var value = a[0] == 0 ? (ushort)0 : (ushort)widths[Math.Min((int)a[0], widths.Length) - 1];
            ushort rc = 0x2019;
            for (int i = 0; i < 20 && rc == 0x2019; i++)
            {
                rc = io.Transact(0x1016, [0xD1BD], BitConverter.GetBytes(value)).code;
                if (rc == 0x2019) Thread.Sleep(50);
            }
            ZoomOk = rc == 0x2001;
            Message = ZoomOk ? "" : $"camera zoom refused (0x{rc:X4})";
            Ready();
        }
        else if (name == "mf") // MfDrive: a = direction (1 nearer, 2 farther), step size
        {
            var rc = io.Transact(0x9204, a).code;
            Driving = rc == 0x2001;
            if (!Driving) Message = $"manual focus refused (0x{rc:X4})";
        }
        else if (name == "set") // a = property, value, size in bytes
        {
            var rc = io.Transact(0x1016, [a[0]], BitConverter.GetBytes(a[1])[..(int)a[2]]).code;
            Message = rc == 0x2001 ? "" : $"camera refused (0x{rc:X4}), check the mode dial";
            Ready();
            nextRefresh = 0;
        }
    }

    public void Set(ushort code, uint value)
    {
        if (!Props.TryGetValue(code, out var p)) return;
        Props[code] = p with { Current = value }; // optimistic; Refresh corrects it
        Commands.Enqueue(("set", [code, value, (uint)p.Size]));
    }

    void Refresh()
    {
        // ISO, aperture, shutter, white balance, auto ISO, exposure mode
        foreach (ushort prop in new ushort[] { 0x500F, 0x5007, 0xD100, 0x5005, 0xD054, 0x500E })
            if (ReadProp(prop) is { } p) Props[prop] = p;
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
            return new Prop(size, current, values);
    }
}
