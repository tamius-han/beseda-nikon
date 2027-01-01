using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

public interface ITransport : IDisposable
{
    (ushort code, byte[] data) Transact(ushort op, uint[] args, byte[] send = null);
}

static class Bytes
{
    public static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    public static byte[] U32(uint v) => BitConverter.GetBytes(v);
    public static byte[] U16(ushort v) => BitConverter.GetBytes(v);
    public static byte[] Args(uint[] a) => a.SelectMany(BitConverter.GetBytes).ToArray();
}

public class Usb : ITransport
{
    const string Lib = "libusb-1.0";
    [DllImport(Lib)] static extern int libusb_init(out IntPtr ctx);
    [DllImport(Lib)] static extern void libusb_exit(IntPtr ctx);
    [DllImport(Lib)] static extern IntPtr libusb_open_device_with_vid_pid(IntPtr ctx, ushort vid, ushort pid);
    [DllImport(Lib)] static extern IntPtr libusb_get_device(IntPtr h);
    [DllImport(Lib)] static extern int libusb_get_max_packet_size(IntPtr dev, byte ep);
    [DllImport(Lib)] static extern int libusb_set_auto_detach_kernel_driver(IntPtr h, int on);
    [DllImport(Lib)] static extern int libusb_claim_interface(IntPtr h, int n);
    [DllImport(Lib)] static extern int libusb_bulk_transfer(IntPtr h, byte ep, byte[] data, int len, out int done, uint ms);
    [DllImport(Lib)] static extern void libusb_close(IntPtr h);
    [DllImport(Lib)] static extern nint libusb_get_device_list(IntPtr ctx, out IntPtr list);
    [DllImport(Lib)] static extern void libusb_free_device_list(IntPtr list, int unref);
    [DllImport(Lib)] static extern int libusb_get_device_descriptor(IntPtr dev, byte[] descriptor);
    [DllImport(Lib)] static extern byte libusb_get_bus_number(IntPtr dev);
    [DllImport(Lib)] static extern byte libusb_get_device_address(IntPtr dev);
    [DllImport(Lib)] static extern int libusb_open(IntPtr dev, out IntPtr h);

    static Usb() => NativeLibrary.SetDllImportResolver(typeof(Usb).Assembly, (name, asm, path) =>
        name == Lib && OperatingSystem.IsLinux() ? NativeLibrary.Load("libusb-1.0.so.0") : IntPtr.Zero);

    IntPtr ctx, h;
    byte epIn, epOut;
    uint tid;
    readonly byte[] chunk = new byte[1 << 20];

    // the Z50s on the bus, without opening them
    static IEnumerable<IntPtr> Cameras(IntPtr ctx, IntPtr list, int count)
    {
        var d = new byte[18];
        for (int i = 0; i < count; i++)
        {
            var dev = Marshal.ReadIntPtr(list, i * IntPtr.Size);
            if (libusb_get_device_descriptor(dev, d) == 0 && BitConverter.ToUInt16(d, 8) == 0x04B0 && BitConverter.ToUInt16(d, 10) == 0x0444)
                yield return dev;
        }
    }

    // empty also when libusb is missing (Android)
    public static List<(byte Bus, byte Address)> List()
    {
        try
        {
            if (libusb_init(out var c) < 0) return [];
            int count = (int)libusb_get_device_list(c, out var list);
            var found = Cameras(c, list, count).Select(d => (libusb_get_bus_number(d), libusb_get_device_address(d))).ToList();
            if (count >= 0) libusb_free_device_list(list, 1);
            libusb_exit(c);
            return found;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return []; }
    }

    public Usb(byte? bus = null, byte address = 0)
    {
        Check(libusb_init(out ctx));
        if (bus == null) h = libusb_open_device_with_vid_pid(ctx, 0x04B0, 0x0444); // Z50
        else
        {
            int count = (int)libusb_get_device_list(ctx, out var list);
            foreach (var d in Cameras(ctx, list, count))
                if (libusb_get_bus_number(d) == bus && libusb_get_device_address(d) == address && libusb_open(d, out h) < 0)
                    h = IntPtr.Zero;
            if (count >= 0) libusb_free_device_list(list, 1);
        }
        if (h == IntPtr.Zero) { libusb_exit(ctx); throw new IOException("Z50 not found on USB (or no permission)"); }
        libusb_set_auto_detach_kernel_driver(h, 1);
        Check(libusb_claim_interface(h, 0));
        var dev = libusb_get_device(h);
        // bulk endpoints are the 512-byte ones
        epIn = new byte[] { 0x81, 0x82, 0x83 }.First(e => libusb_get_max_packet_size(dev, e) == 512);
        epOut = new byte[] { 1, 2, 3 }.First(e => libusb_get_max_packet_size(dev, e) == 512);
    }

    static void Check(int rc) { if (rc < 0) throw new IOException($"libusb error {rc}"); }

    void Send(ushort kind, ushort code, byte[] payload)
    {
        var p = Bytes.Join(Bytes.U32((uint)(12 + payload.Length)), Bytes.U16(kind), Bytes.U16(code), Bytes.U32(tid), payload);
        Check(libusb_bulk_transfer(h, epOut, p, p.Length, out _, 5000));
    }

    (ushort kind, ushort code, byte[] body) Receive()
    {
        var buf = new MemoryStream();
        int size = int.MaxValue;
        while (buf.Length < size)
        {
            Check(libusb_bulk_transfer(h, epIn, chunk, chunk.Length, out int n, 5000));
            buf.Write(chunk, 0, n);
            if (buf.Length >= 12) size = BitConverter.ToInt32(buf.GetBuffer(), 0);
        }
        var b = buf.ToArray();
        return (BitConverter.ToUInt16(b, 4), BitConverter.ToUInt16(b, 6), b[12..size]);
    }

    public (ushort code, byte[] data) Transact(ushort op, uint[] args, byte[] send = null)
    {
        Send(1, op, Bytes.Args(args));
        if (send != null) Send(2, op, send);
        var data = Array.Empty<byte>();
        var r = Receive();
        if (r.kind == 2) { data = r.body; r = Receive(); }
        tid++;
        return (r.code, data);
    }

    public void Dispose() { libusb_close(h); libusb_exit(ctx); }
}

public class WiFi : ITransport
{
    public static byte[] Guid = System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(Dns.GetHostName()));
    readonly TcpClient cmd, evt;
    public readonly string Name = ""; // what the camera calls itself
    uint tid;

    // connected: a connection to the camera that is open already, to be used as it is
    public WiFi(string host, TcpClient connected = null, Link link = null)
    {
        try
        {
            cmd = connected ?? Open(host, 5000, link);
            Send(cmd, 1, Guid, Encoding.Unicode.GetBytes("Z50 Remote\0"), Bytes.U32(0x10000));
            var (kind, body) = Receive(cmd);
            if (kind != 2) throw new IOException("Camera rejected the connection (not paired?)");
            // after the connection number and GUID: the name, then the protocol version
            if (body.Length > 24) Name = Encoding.Unicode.GetString(body, 20, body.Length - 24).Split('\0')[0];
            evt = Open(host, 5000, link);
            Send(evt, 3, body[..4]);
            Receive(evt);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static TcpClient Open(string host, int timeoutMs, Link link = null)
    {
        var c = link?.NewClient() ?? new TcpClient { ReceiveTimeout = 10000 };
        try
        {
            if (!c.ConnectAsync(host, 15740).Wait(timeoutMs)) throw new IOException($"no answer from {host}");
        }
        catch
        {
            c.Dispose();
            throw;
        }
        return c;
    }

    static void Send(TcpClient c, uint kind, params byte[][] parts)
    {
        var body = Bytes.Join(parts);
        c.GetStream().Write(Bytes.Join(Bytes.U32((uint)(8 + body.Length)), Bytes.U32(kind), body));
    }

    static (uint, byte[]) Receive(TcpClient c)
    {
        var head = new byte[8];
        c.GetStream().ReadExactly(head);
        var body = new byte[BitConverter.ToInt32(head, 0) - 8];
        c.GetStream().ReadExactly(body);
        return (BitConverter.ToUInt32(head, 4), body);
    }

    public (ushort code, byte[] data) Transact(ushort op, uint[] args, byte[] send = null)
    {
        Send(cmd, 6, Bytes.U32(send == null ? 1u : 2u), Bytes.U16(op), Bytes.U32(tid), Bytes.Args(args));
        if (send != null)
        {
            Send(cmd, 9, Bytes.U32(tid), BitConverter.GetBytes((ulong)send.Length));
            Send(cmd, 12, Bytes.U32(tid), send);
        }
        var data = new MemoryStream();
        while (true)
        {
            var (kind, body) = Receive(cmd);
            if (kind is 10 or 12) data.Write(body, 4, body.Length - 4);
            else if (kind == 7) { tid++; return (BitConverter.ToUInt16(body, 0), data.ToArray()); }
        }
    }

    public void Dispose() { cmd?.Dispose(); evt?.Dispose(); }

    // Find the camera and connect to it. The camera takes a connection that is closed
    // without a greeting for a failed one and switches its Wi-Fi off, so no connection
    // is ever made just to see whether something is there.
    public static WiFi Find()
    {
        var networks = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetIPProperties()).ToList();
        static bool V4(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any);
        string error = "No camera found on the network";

        // on the camera's own Wi-Fi the camera is the router
        foreach (var gateway in networks.SelectMany(n => n.GatewayAddresses).Select(g => g.Address).Where(V4).Distinct())
        {
            TcpClient c;
            try { c = Open(gateway.ToString(), 1500); }
            catch { continue; } // an ordinary router
            try { return new WiFi(gateway.ToString(), c); }
            catch (Exception e) { error = $"{gateway}: {e.Message}"; }
        }

        // else the camera is another machine on the same network
        var hosts = networks.SelectMany(n => n.UnicastAddresses).Select(u => u.Address).Where(V4)
            .Select(a => a.ToString()).Select(a => a[..a.LastIndexOf('.')]).Distinct()
            .SelectMany(prefix => Enumerable.Range(1, 254).Select(n => $"{prefix}.{n}"));
        var tries = hosts.Select(async host =>
        {
            var c = new TcpClient { ReceiveTimeout = 10000 };
            try { await c.ConnectAsync(host, 15740).WaitAsync(TimeSpan.FromMilliseconds(600)); return (host, c); }
            catch { c.Dispose(); return (host, null); }
        }).ToArray();
        WiFi found = null;
        foreach (var (host, c) in Task.WhenAll(tries).Result)
        {
            if (c == null) continue;
            if (found != null) { c.Dispose(); continue; }
            try { found = new WiFi(host, c); }
            catch (Exception e) { error = $"{host}: {e.Message}"; }
        }
        return found ?? throw new IOException(error);
    }
}
