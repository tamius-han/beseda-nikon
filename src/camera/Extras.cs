using Godot;
using System;
using System.IO;

public partial class Camera
{
    public volatile bool WantLevel, CameraControl; // camera: its own dials and buttons work too
    public volatile byte[] GhostJpeg;
    Vector3? angles;
    public Vector3? Angles => angles;
    bool shared; // what the camera was last told
    long levelAt;

    void PollExtras()
    {
        if (shared != CameraControl && io.Transact(0x90C2, [CameraControl ? 0u : 1u]).code != 0x2019) shared = CameraControl;
        if (!WantLevel || System.Environment.TickCount64 < levelAt) return;
        levelAt = System.Environment.TickCount64 + 200;
        // degrees as 16.16 fixed point, 0..360
        float? Read(ushort prop)
        {
            if (ReadProp(prop) is not { } p) return null;
            float d = (int)p.Current / 65536f;
            return d > 180 ? d - 360 : d;
        }
        angles = Read(0xD067) is { } roll && Read(0xD07D) is { } pitch && Read(0xD07E) is { } yaw ? new Vector3(roll, pitch, yaw) : null;
    }

    // a photo on the card, at screen size
    void FetchGhost(uint handle)
    {
        var (rc, data) = io.Transact(0x90C4, [handle]); // GetLargeThumb
        if (rc == 0x2001) GhostJpeg = data;
        else Message = $"could not fetch the picture (0x{rc:X4})";
    }

    // Manual + AF: where did autofocus leave the lens? Count to the near limit, which also
    // fixes the origin again, and go back
    void Locate()
    {
        try
        {
            int distance = MeasureDistance();
            LensPosition = 0;
            MoveTo(distance, true);
            Measured = distance;
        }
        catch (InvalidDataException e) { LensPosition = -1; Message = e.Message; }
        finally { Stacking = false; }
    }
}
