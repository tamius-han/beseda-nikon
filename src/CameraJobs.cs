using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

// Download Photo into Folder, or delete it (with its RAW file) when Folder is null
public record CardJob(Photo Photo, string Folder);

// Jobs run one at a time, in the order asked for, and outlive the gallery
public partial class Camera
{
    public readonly ConcurrentQueue<CardJob> Jobs = new();
    public readonly ConcurrentQueue<uint> Deleted = new(); // JPEG handles
    public volatile string JobText = "";

    // camera thread only: state of the first job
    CardJob job;
    Info target;
    MemoryStream saved;
    uint[] siblings; // files that may be the RAW partner, nearest first
    int sibling;
    readonly HashSet<uint> unsaved = new(); // downloads that failed

    void DropJobs()
    {
        if (!Jobs.IsEmpty) Message = "connection lost: downloads and deletions cancelled";
        Jobs.Clear();
        job = null;
        unsaved.Clear();
    }

    void Finish(string result)
    {
        Message = result;
        Jobs.TryDequeue(out _);
        job = null;
        (saved, siblings, JobText) = (null, null, "");
    }

    // one small piece of the first job
    void JobStep()
    {
        if (!Jobs.TryPeek(out var next)) return;
        var photo = next.Photo;
        if (job != next)
        {
            // X after Y on a photo that did not get saved must not lose it
            if (next.Folder == null && unsaved.Remove(photo.Handle)) { job = next; Finish($"{photo.Name} not deleted: saving it failed"); return; }
            var (rc, info) = ReadInfo(photo.Handle);
            if (rc == Busy) { Thread.Sleep(30); return; }
            job = next;
            (saved, siblings, sibling, target) = (new MemoryStream(), null, 0, info);
            if (info == null || info.Name != photo.Name || info.Date != photo.Date) Finish($"{photo.Name} is no longer on the card");
            return;
        }
        if (job.Folder != null) DownloadStep();
        else DeleteStep();
    }

    void DownloadStep()
    {
        var photo = job.Photo;
        void Fail(string why) { unsaved.Add(photo.Handle); Finish($"could not save {photo.Name}: {why}"); }
        var (rc, data) = io.Transact(0x101B, [photo.Handle, (uint)saved.Length, 1 << 20]); // GetPartialObject
        if (rc == Busy) { Thread.Sleep(30); return; }
        if (rc != OK || data.Length == 0) { Fail($"camera returned 0x{rc:X4}"); return; }
        saved.Write(data);
        var more = Jobs.Count > 1 ? $"   (+{Jobs.Count - 1})" : "";
        JobText = $"saving {photo.Name} {Math.Min(100, 100 * saved.Length / Math.Max(1, target.Size))}%{more}";
        if (saved.Length < target.Size) return;
        try
        {
            var path = Store(job.Folder, photo, saved.ToArray());
            unsaved.Remove(photo.Handle);
            Finish($"saved {path}");
        }
        catch (Exception e) { Fail(e.Message); }
    }

    // Never overwrites: a different file of the same name gets a number
    static string Store(string folder, Photo photo, byte[] data)
    {
        Directory.CreateDirectory(folder);
        var stem = Path.GetFileNameWithoutExtension(photo.Name);
        var ext = Path.GetExtension(photo.Name);
        var path = Path.Combine(folder, stem + ext);
        for (int n = 1; File.Exists(path); n++)
        {
            if (new FileInfo(path).Length == data.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return path;
            path = Path.Combine(folder, $"{stem}_{n}{ext}");
        }
        var part = path + ".part"; // no half-written photo under the real name
        File.WriteAllBytes(part, data);
        File.Move(part, path);
        if (photo.Date.Length >= 15 && DateTime.TryParseExact(photo.Date[..15], "yyyyMMdd'T'HHmmss",
                null, System.Globalization.DateTimeStyles.None, out var taken))
            File.SetLastWriteTime(path, taken);
        return path;
    }

    // Finds the RAW file (same card, folder and name), then deletes it and the JPEG
    void DeleteStep()
    {
        var photo = job.Photo;
        JobText = $"deleting {photo.Name}...";
        if (target.Protection != 0) { Finish($"{photo.Name} is protected: nothing deleted"); return; }
        if (IsRaw(photo.Name)) siblings = []; // listed because it has no JPEG
        if (siblings == null)
        {
            var (rc, files) = Folder(target.Storage, target.Parent);
            if (rc == Busy) { Thread.Sleep(30); return; }
            if (files == null) { Finish($"could not look for a RAW file: {photo.Name} not deleted"); return; }
            // the partner was written at the same time, so its handle is close
            siblings = files.Where(h => h != photo.Handle)
                .OrderBy(h => Math.Abs((long)h - photo.Handle)).ToArray();
        }
        uint raw = 0;
        var stem = Path.GetFileNameWithoutExtension(photo.Name);
        // a few at a time, so live view keeps moving
        for (long until = Environment.TickCount64 + 30; sibling < siblings.Length && Environment.TickCount64 < until; sibling++)
        {
            var (rc, info) = ReadInfo(siblings[sibling]);
            if (rc == Busy) return;
            if (info == null) { Finish($"could not look for a RAW file: {photo.Name} not deleted"); return; }
            if (info.Storage != target.Storage || info.Parent != target.Parent
                || !IsRaw(info.Name)
                || !Path.GetFileNameWithoutExtension(info.Name).Equals(stem, StringComparison.OrdinalIgnoreCase)) continue;
            if (info.Protection != 0) { Finish($"{info.Name} is protected: nothing deleted"); return; }
            raw = siblings[sibling];
            break;
        }
        if (raw == 0 && sibling < siblings.Length) return;

        // RAW first: if it fails, the JPEG is still listed and can be retried
        if (raw != 0 && Delete(raw) is var bad && bad != OK) { Finish($"camera refused to delete the RAW file (0x{bad:X4}): nothing deleted"); return; }
        var result = Delete(photo.Handle);
        if (result != OK) { Finish($"could not delete {photo.Name} (0x{result:X4}){(raw != 0 ? ", its RAW file is gone" : "")}"); return; }
        Deleted.Enqueue(photo.Handle);
        Gallery?.Forget(photo.Handle);
        Finish($"deleted {photo.Name}{(raw != 0 ? " and its RAW file" : "")}");
    }

    ushort Delete(uint handle)
    {
        ushort rc = Busy;
        for (int i = 0; i < 100 && rc == Busy; i++)
        {
            rc = io.Transact(0x100B, [handle, 0]).code; // DeleteObject
            if (rc == Busy) Thread.Sleep(50);
        }
        Ready();
        return rc;
    }
}
