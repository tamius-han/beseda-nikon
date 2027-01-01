using System;

// Start: tick count when recording began, -1 if it was already running when we connected.
// LeftMs: what the camera said was left at tick count LeftAt, -1 if it has not said.
public record RecordState(long Start, long LeftMs, long LeftAt);

// Video recording to the card. The camera takes the start command only with its
// photo/video switch on video.
public partial class Camera
{
    public volatile RecordState Recording; // null when not recording
    volatile int videoSwitch = -1;         // 0 photo, 1 video, -1 the camera does not say
    public bool VideoMode => videoSwitch == 1;
    long statusAt, commandAt;
    bool sawIdle, applicationMode;

    void ResetRecording()
    {
        Recording = null;
        shootAt = 0;
        videoSwitch = -1;
        statusAt = commandAt = 0;
        sawIdle = applicationMode = false;
    }

    public volatile int CountdownMs; // self-timer, 0 = off
    long shootAt, shownSecond;

    // with a timer the first press starts it and a second one calls it off
    void Shutter()
    {
        if (CountdownMs > 0 && Recording == null)
        {
            (shootAt, shownSecond) = (shootAt == 0 ? Environment.TickCount64 + CountdownMs : 0, 0);
            if (shootAt == 0) Message = "timer cancelled";
            return;
        }
        Fire();
    }

    // record in video mode, else take a photo
    void Fire()
    {
        if (Recording != null) { StopRecording(); return; }
        // if the switch position is unknown, just try: photo mode refuses to record
        if (videoSwitch != 0 && StartRecording(quiet: videoSwitch < 0)) return;
        if (videoSwitch == 1) return;
        io.Transact(0x9207, [0xFFFFFFFF, RecordTo == 1 ? 1u : 0u]);
        Ready();
    }

    ushort Send(ushort op)
    {
        ushort rc = 0x2019;
        for (int i = 0; i < 50 && rc == 0x2019; i++)
        {
            rc = io.Transact(op, []).code;
            if (rc == 0x2019) System.Threading.Thread.Sleep(100);
        }
        return rc;
    }

    bool StartRecording(bool quiet)
    {
        var rc = Send(0x920A);
        if (rc != 0x2001 && videoSwitch == 1) // some bodies want "application mode" first
        {
            applicationMode = io.Transact(0x1016, [0xD1F0], [1]).code == 0x2001;
            if (applicationMode) { Ready(); rc = Send(0x920A); }
        }
        if (rc != 0x2001)
        {
            if (!quiet) Message = $"recording refused: {Refusal(rc)}";
            LeaveApplicationMode();
            return false;
        }
        commandAt = Environment.TickCount64;
        Recording = new(commandAt, -1, commandAt);
        Ready();
        return true;
    }

    void StopRecording()
    {
        var rc = Send(0x920B);
        if (rc != 0x2001) { Message = $"could not stop recording (0x{rc:X4})"; return; }
        commandAt = Environment.TickCount64;
        Recording = null;
        Ready();
        LeaveApplicationMode();
    }

    void LeaveApplicationMode()
    {
        if (!applicationMode) return;
        io.Transact(0x1016, [0xD1F0], [0]);
        applicationMode = false;
    }

    string Refusal(ushort rc)
    {
        if (rc == 0xA00B) return "live view is off";
        // the camera keeps the reason as a set of bits
        var (code, d) = io.Transact(0x1015, [0xD0A4]);
        uint why = code == 0x2001 && d.Length >= 4 ? BitConverter.ToUInt32(d) : 0;
        return why != 0 ? $"0x{rc:X4}, reason 0x{why:X8}" : $"0x{rc:X4} (check the card)";
    }

    // Twice a second: notice recording that started or ended without us (camera button,
    // full card, clip limit) and read the time left
    void PollRecording()
    {
        long now = Environment.TickCount64;
        if (shootAt != 0)
        {
            long second = (shootAt - now + 999) / 1000;
            if (second <= 0) { shootAt = 0; Message = "shutter"; Fire(); }
            else if (second != shownSecond) { shownSecond = second; Message = $"{second}..."; }
        }
        if (now < statusAt) return;
        statusAt = now + 500;

        var (rc, d) = io.Transact(0x90C7, []); // events: count, then code and parameter each
        if (rc == 0x2001 && d.Length >= 2)
            for (int i = 0, at = 2; i < BitConverter.ToUInt16(d) && at + 6 <= d.Length; i++, at += 6)
                switch (BitConverter.ToUInt16(d, at))
                {
                    case 0x4002 or 0xC101: Download(BitConverter.ToUInt32(d, at + 2)); break; // new photo
                    case 0xC10A: Seen(true, now); break;                                // started
                    case 0xC108: Seen(false, now); break;                               // complete
                    case 0xC105: Seen(false, now, "recording was interrupted"); break;
                }

        // The status header costs a whole frame, so it is left out while a replay or other
        // automation is timing its moves; the overlay counts on by itself meanwhile
        if (Stacking || (videoSwitch == 0 && Recording == null)) return;
        (rc, d) = io.Transact(0x9428, []); // GetLiveViewImageEx
        // version 1.0 header: 512 bytes, big-endian
        if (rc != 0x2001 || d.Length < 512 || d[0] + d[1] != 1) return;
        Seen(d[392] == 1, now);
        if (Recording != null && d[392] == 1)
        {
            long left = (uint)(d[384] << 24 | d[385] << 16 | d[386] << 8 | d[387]);
            Recording = Recording with { LeftMs = left, LeftAt = now };
        }
    }

    void Seen(bool on, long now, string ended = "recording stopped")
    {
        if (now - commandAt < 1500) return; // may still be from before our last command
        if (on && Recording == null) Recording = new(sawIdle ? now : -1, -1, now);
        else if (!on && Recording != null)
        {
            Recording = null;
            Message = ended;
            LeaveApplicationMode();
        }
        if (!on) sawIdle = true;
    }
}
