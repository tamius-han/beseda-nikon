using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

// A file on the card. Thumb is a JPEG, null if the camera gave none.
public record Photo(uint Handle, string Name, string Date, uint Size, int Orientation, byte[] Thumb);
// Jpeg is null when the picture could not be read
public record FullImage(uint Handle, byte[] Jpeg);

// One visit to the gallery: the UI says what it wants, the camera thread fills it in
public class Browse
{
    public volatile int Wanted;        // how many photos to list so far
    public volatile uint Open;         // handle to fetch in full, 0 = none
    public volatile FullImage Full;
    public volatile int Percent;       // of the full picture
    public volatile bool Done;         // nothing left to list
    public volatile string Error = "";
    public readonly ConcurrentQueue<Photo> Loaded = new();

    // camera thread only
    internal uint[] Handles;
    internal int Next, Count;
    internal uint PartHandle;
    internal MemoryStream Part;
    internal readonly Dictionary<uint, Photo> Known = new();
    // for telling whether a RAW file has a JPEG beside it
    internal readonly Dictionary<uint, Camera.Info> Infos = new();
    internal readonly HashSet<(uint, uint, string)> Jpegs = new(); // card, folder, name
    internal readonly Dictionary<(uint, uint), uint[]> Folders = new();
    internal uint[] Candidates;
    internal uint SearchFor;
    internal int Searched;

    // camera thread only: a file was deleted
    internal void Forget(uint handle)
    {
        int at = Handles == null ? -1 : Array.IndexOf(Handles, handle);
        if (at < 0) return;
        Handles = Handles.Where(h => h != handle).ToArray();
        if (at < Next) { Next--; Count--; }
        Infos.Remove(handle);
        if (Open == handle) Open = 0;
    }
}

public partial class Camera
{
    public volatile Browse Gallery; // null = live view

    const ushort OK = 0x2001, Busy = 0x2019;

    // Does one small piece of work, so that commands are still served in between
    void BrowseStep(Browse b)
    {
        if (b.Handles == null) ListHandles(b);
        else if (b.Open != 0 && b.Full?.Handle != b.Open) FetchFull(b);
        else if (b.Count < b.Wanted && b.Next < b.Handles.Length) ListNext(b);
        else Thread.Sleep(30);
        b.Done = b.Handles != null && b.Next >= b.Handles.Length;
    }

    void ListHandles(Browse b)
    {
        var (rc, d) = io.Transact(0x1007, [0xFFFFFFFF, 0, 0]); // GetObjectHandles: all cards
        if (rc != OK || d.Length < 4)
        {
            if (rc != Busy) b.Error = $"cannot read the card (0x{rc:X4})";
            Thread.Sleep(300);
            return;
        }
        b.Error = "";
        // Assumes later files get higher handles, so this is newest first
        b.Handles = Handles(d).OrderByDescending(h => h).ToArray();
    }

    void ListNext(Browse b)
    {
        uint handle = b.Handles[b.Next];
        var (rc, info) = Lookup(b, handle);
        if (rc == Busy) { Thread.Sleep(30); return; }
        // JPEGs, and RAW files that have no JPEG
        if (info != null && IsRaw(info.Name))
        {
            var paired = HasJpeg(b, handle, info);
            if (paired == null) return; // still looking, carry on next time
            if (paired == true) info = null;
        }
        b.Next++;
        if (info == null || !(IsJpeg(info.Name) || IsRaw(info.Name))) return;

        // EXIF orientation is near the start of the file
        var (prc, head) = io.Transact(0x101B, [handle, 0, 4096]); // GetPartialObject
        int orientation = prc == OK ? Exif.Orientation(head) : 1;
        var thumb = ReadJpeg(0x90C4, handle) ?? ReadJpeg(0x100A, handle); // large thumb, else 160x120
        var photo = new Photo(handle, info.Name, info.Date, info.Size, orientation, thumb);
        b.Known[handle] = photo;
        b.Loaded.Enqueue(photo);
        b.Count++;
    }

    static bool IsJpeg(string name) => Path.GetExtension(name).ToUpperInvariant() is ".JPG" or ".JPEG";

    static bool IsRaw(string name) => Path.GetExtension(name).ToUpperInvariant() is ".NEF" or ".NRW";

    static (uint, uint, string) Pair(Info i) => (i.Storage, i.Parent, Path.GetFileNameWithoutExtension(i.Name).ToUpperInvariant());

    (ushort rc, Info info) Lookup(Browse b, uint handle)
    {
        if (b.Infos.TryGetValue(handle, out var known)) return (OK, known);
        var (rc, info) = ReadInfo(handle);
        if (info != null)
        {
            b.Infos[handle] = info;
            if (IsJpeg(info.Name)) b.Jpegs.Add(Pair(info));
        }
        return (rc, info);
    }

    // the files in a folder, or everything if the camera will not narrow it down
    (ushort rc, uint[] handles) Folder(uint storage, uint parent)
    {
        var (rc, d) = io.Transact(0x1007, [storage, 0, parent]);
        if (rc != OK && rc != Busy) (rc, d) = io.Transact(0x1007, [0xFFFFFFFF, 0, 0]);
        return (rc, rc == OK && d.Length >= 4 ? Handles(d) : null);
    }

    static uint[] Handles(byte[] d) => Enumerable.Range(0, BitConverter.ToInt32(d, 0))
        .Select(i => BitConverter.ToUInt32(d, 4 + 4 * i)).ToArray();

    // null = not known yet. A partner is normally found at once; only a RAW file
    // without one, among JPEGs, costs a read of the whole folder (kept for the rest)
    bool? HasJpeg(Browse b, uint handle, Info raw)
    {
        if (b.Jpegs.Contains(Pair(raw))) return true;
        var key = (raw.Storage, raw.Parent);
        if (!b.Folders.TryGetValue(key, out var files))
        {
            // a folder without a single JPEG (RAW-only shooting) needs no search
            var (frc, d) = io.Transact(0x1007, [raw.Storage, 0x3801, raw.Parent]);
            if (frc == Busy) return null;
            if (frc == OK && d.Length >= 4 && BitConverter.ToInt32(d, 0) == 0) files = [];
            else
            {
                (frc, files) = Folder(raw.Storage, raw.Parent);
                if (files == null) return null;
            }
            b.Folders[key] = files;
        }
        if (b.SearchFor != handle)
            (b.SearchFor, b.Searched, b.Candidates) = (handle, 0, files.OrderBy(h => Math.Abs((long)h - handle)).ToArray());
        for (long until = Environment.TickCount64 + 30; b.Searched < b.Candidates.Length; b.Searched++)
        {
            if (Environment.TickCount64 >= until) return null;
            var (rc, _) = Lookup(b, b.Candidates[b.Searched]);
            if (rc == Busy) return null;
            if (b.Jpegs.Contains(Pair(raw))) return true;
        }
        return false;
    }

    public record Info(uint Storage, ushort Protection, uint Size, uint Parent, string Name, string Date);

    (ushort rc, Info info) ReadInfo(uint handle)
    {
        var (rc, d) = io.Transact(0x1008, [handle]); // GetObjectInfo
        if (rc != OK || d.Length < 53) return (rc, null);
        int at = 52;
        string Text() // PTP string: length with the final 0, then UTF-16
        {
            if (at >= d.Length) return "";
            int n = d[at++];
            var s = Encoding.Unicode.GetString(d, at, Math.Min(2 * n, d.Length - at)).TrimEnd('\0');
            at += 2 * n;
            return s;
        }
        var name = Text();
        var date = Text(); // YYYYMMDDThhmmss
        return (rc, new Info(BitConverter.ToUInt32(d, 0), BitConverter.ToUInt16(d, 6),
            BitConverter.ToUInt32(d, 8), BitConverter.ToUInt32(d, 38), name, date));
    }

    byte[] ReadJpeg(ushort op, uint handle)
    {
        ushort rc = Busy;
        byte[] data = [];
        for (int i = 0; i < 50 && rc == Busy; i++)
        {
            (rc, data) = io.Transact(op, [handle]);
            if (rc == Busy) Thread.Sleep(30);
        }
        int start = rc == OK ? data.AsSpan().IndexOf(new byte[] { 0xFF, 0xD8, 0xFF }) : -1;
        return start >= 0 ? data[start..] : null;
    }

    // pictures come in 1 MB pieces, so B can abandon one halfway
    void FetchFull(Browse b)
    {
        uint handle = b.Open;
        if (!b.Known.TryGetValue(handle, out var photo)) { b.Full = new(handle, null); return; }
        if (b.PartHandle != handle) (b.PartHandle, b.Part, b.Percent) = (handle, new MemoryStream(), 0);
        var (rc, data) = io.Transact(0x101B, [handle, (uint)b.Part.Length, 1 << 20]);
        if (rc == Busy) { Thread.Sleep(30); return; }
        b.Part.Write(data);
        if (rc == OK && data.Length > 0 && b.Part.Length < photo.Size)
        {
            b.Percent = (int)(100 * b.Part.Length / photo.Size);
            return;
        }
        var whole = rc == OK && b.Part.Length >= photo.Size ? b.Part.ToArray() : null;
        // Godot cannot decode RAW: show the JPEG the camera stored inside it
        if (whole != null && IsRaw(photo.Name)) whole = Exif.Preview(whole) ?? photo.Thumb;
        b.Full = new(handle, whole);
        (b.PartHandle, b.Part) = (0, null);
    }
}

public static class Exif
{
    // 1 = upright, 3 = upside down, 6 = turn right, 8 = turn left
    public static int Orientation(byte[] d)
    {
        // a NEF is a TIFF from byte 0; in a JPEG the TIFF block follows "Exif\0\0"
        int tiff = 0;
        if (d.Length > 2 && d[0] == 0xFF && d[1] == 0xD8)
        {
            int at = d.AsSpan().IndexOf("Exif\0\0"u8);
            if (at < 0) return 1;
            tiff = at + 6;
        }
        if (!Start(d, tiff, out long ifd)) return 1;
        return Tags(d, tiff, ifd).TryGetValue(0x0112, out var tag) ? (int)tag.value : 1;
    }

    // the largest JPEG stored in a NEF, null if none is found
    public static byte[] Preview(byte[] d)
    {
        if (!Start(d, 0, out long first)) return null;
        var ifds = new List<long> { first };
        var main = Tags(d, 0, first);
        if (main.TryGetValue(0x014A, out var sub)) // SubIFDs: one offset, or a list
            for (int i = 0; i < Math.Min(sub.count, 8u); i++)
                if (sub.count == 1) ifds.Add(sub.value);
                else if (sub.value + 4 * i + 4 <= d.Length) ifds.Add(Read(d, 0, sub.value + 4 * i, 4));
        byte[] best = null;
        foreach (var ifd in ifds)
        {
            var tags = Tags(d, 0, ifd);
            if (!tags.TryGetValue(0x0201, out var at) || !tags.TryGetValue(0x0202, out var size)) continue;
            if ((long)at.value + size.value <= d.Length && size.value > (best?.Length ?? 2))
                best = d[(int)at.value..(int)(at.value + size.value)];
        }
        return best;
    }

    static bool Start(byte[] d, int tiff, out long ifd)
    {
        ifd = 0;
        if (tiff + 8 > d.Length || (d[tiff] != 'I' && d[tiff] != 'M')) return false;
        ifd = tiff + (long)Read(d, tiff, tiff + 4, 4);
        return true;
    }

    static uint Read(byte[] d, int tiff, long at, int size)
    {
        bool little = d[tiff] == 'I';
        uint v = 0;
        for (int i = 0; i < size; i++) v |= (uint)d[at + i] << (8 * (little ? i : size - 1 - i));
        return v;
    }

    // tag -> (first value or offset, count)
    static Dictionary<ushort, (uint value, uint count)> Tags(byte[] d, int tiff, long ifd)
    {
        var tags = new Dictionary<ushort, (uint, uint)>();
        if (ifd + 2 > d.Length) return tags;
        int n = (int)Read(d, tiff, ifd, 2);
        for (long e = ifd + 2; n-- > 0 && e + 12 <= d.Length; e += 12)
        {
            uint type = Read(d, tiff, e + 2, 2), count = Read(d, tiff, e + 4, 4);
            int size = type == 3 && count == 1 ? 2 : 4; // a lone SHORT sits at the front
            tags[(ushort)Read(d, tiff, e, 2)] = (Read(d, tiff, e + 8, size), count);
        }
        return tags;
    }
}
