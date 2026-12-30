using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

public partial class Camera
{
    public volatile int RecordTo;   // 0 camera, 1 PC, 2 both
    public string SaveTo = "";
    public volatile string[] ImageSizes = [];
    public volatile string ImageSize = "";

    // the image size property is a string, unlike the rest
    static string ReadText(byte[] d, ref int at)
    {
        int n = d[at++];
        var s = Encoding.Unicode.GetString(d, at, n * 2).TrimEnd('\0');
        at += n * 2;
        return s;
    }

    void ReadSettings(uint[] codes)
    {
        foreach (var code in codes)
            if (ReadProp((ushort)code) is { } p) Props[(ushort)code] = p;
        var (rc, d) = io.Transact(0x1014, [0x5003]);
        if (rc != 0x2001 || d.Length < 8) return;
        int at = 5;
        ReadText(d, ref at); // factory value
        ImageSize = ReadText(d, ref at);
        if (d[at++] != 2) return;
        var list = new string[BitConverter.ToUInt16(d, at)];
        at += 2;
        for (int i = 0; i < list.Length; i++) list[i] = ReadText(d, ref at);
        ImageSizes = list;
    }

    void WriteImageSize(int index)
    {
        if (index >= ImageSizes.Length) return;
        var s = ImageSizes[index] + "\0";
        var rc = io.Transact(0x1016, [0x5003], [(byte)s.Length, .. Encoding.Unicode.GetBytes(s)]).code;
        if (rc == 0x2001) ImageSize = ImageSizes[index];
        else Message = $"camera refused (0x{rc:X4})";
    }

    // fetch a new photo to the computer: ObjectInfo has the file name at byte 52
    void Download(uint handle)
    {
        if (RecordTo == 0 || SaveTo == "") return;
        if (handle == 0) handle = 0xFFFF0001; // the SDRAM buffer
        var (rc, info) = io.Transact(0x1008, [handle]);
        if (rc != 0x2001 || info.Length < 54) return;
        int at = 52;
        var name = Path.GetFileName(ReadText(info, ref at));
        (rc, var data) = io.Transact(0x1009, [handle]);
        if (rc != 0x2001) { Message = $"could not download {name}"; return; }
        try
        {
            Directory.CreateDirectory(SaveTo);
            var file = Path.Combine(SaveTo, name);
            for (int n = 2; File.Exists(file); n++)
                file = Path.Combine(SaveTo, $"{Path.GetFileNameWithoutExtension(name)}-{n}{Path.GetExtension(name)}");
            File.WriteAllBytes(file, data);
            Message = $"saved {Path.GetFileName(file)}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = $"not saved: {e.Message}"; }
    }
}
