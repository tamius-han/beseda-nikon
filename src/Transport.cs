using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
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

    static Usb() => NativeLibrary.SetDllImportResolver(typeof(Usb).Assembly, (name, asm, path) =>
        name == Lib && OperatingSystem.IsLinux() ? NativeLibrary.Load("libusb-1.0.so.0") : IntPtr.Zero);

    IntPtr ctx, h;
    byte epIn, epOut;
    uint tid;
    readonly byte[] chunk = new byte[1 << 20];

    public Usb()
    {
        Check(libusb_init(out ctx));
        h = libusb_open_device_with_vid_pid(ctx, 0x04B0, 0x0444); // Z50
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
    uint tid;

    public WiFi(string host)
    {
        cmd = Open(host);
        Send(cmd, 1, Guid, Encoding.Unicode.GetBytes("Z50 Remote\0"), Bytes.U32(0x10000));
        var (kind, body) = Receive(cmd);
        if (kind != 2) throw new IOException("Camera rejected the connection (not paired?)");
        evt = Open(host);
        Send(evt, 3, body[..4]);
        Receive(evt);
    }

    static TcpClient Open(string host)
    {
        var c = new TcpClient { ReceiveTimeout = 10000 };
        c.Connect(host, 15740);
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

    public static IEnumerable<string> Scan()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Connect("192.0.2.1", 9);
        var ip = ((IPEndPoint)probe.LocalEndPoint).Address.ToString();
        var prefix = ip[..ip.LastIndexOf('.')];
        var tasks = Enumerable.Range(1, 254).Select(async n =>
        {
            using var c = new TcpClient();
            var host = $"{prefix}.{n}";
            try { await c.ConnectAsync(host, 15740).WaitAsync(TimeSpan.FromMilliseconds(600)); return host; }
            catch { return null; }
        }).ToArray();
        return Task.WhenAll(tasks).Result.Where(x => x != null);
    }
}
