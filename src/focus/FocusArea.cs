using System.IO;
using System.Linq;

// AF-area mode. Focus automation always focuses with the smallest area there is
public partial class Camera
{
    public const ushort AfArea = 0x501C; // FocusMeteringMode, what the Z50 uses for stills
    const uint Pinpoint = 0x8017, SinglePoint = 0x8010;

    public volatile bool WantPinpoint; // set by the screen while focus automation is in use
    bool pinned;
    // what the user had before, to put back afterwards
    (ushort modeProp, Prop mode, Prop area)? userFocus;

    // camera thread; throws when the camera will not switch
    void UsePinpoint()
    {
        ushort modeProp = 0xD061;
        var mode = ReadProp(modeProp) ?? ReadProp(modeProp = 0xD161);
        var area = ReadProp(AfArea) ?? throw new InvalidDataException("camera does not report its AF area");
        userFocus ??= (modeProp, mode, area);
        if (mode != null && mode.Current != 0) // pinpoint only exists in AF-S
        {
            Write(modeProp, 0, mode.Size);
            area = ReadProp(AfArea) ?? area; // the choices depend on the AF mode
        }
        uint smallest = area.Values.Length == 0 || area.Values.Contains(Pinpoint) ? Pinpoint : SinglePoint;
        if (area.Current != smallest) Write(AfArea, smallest, area.Size);
    }

    void RestoreFocusArea()
    {
        if (userFocus is not { } saved) return;
        var (modeProp, mode, area) = saved;
        // AF mode first, as it limits the areas on offer
        if (mode != null && ReadProp(modeProp)?.Current != mode.Current) Write(modeProp, mode.Current, mode.Size);
        if (ReadProp(AfArea)?.Current != area.Current) Write(AfArea, area.Current, area.Size);
        userFocus = null; // only once it is back, so a failed restore keeps it
    }

    // follows WantPinpoint; tried once per change, FocusOn insists on its own
    void SyncFocusArea()
    {
        bool want = WantPinpoint;
        if (want == pinned) return;
        pinned = want;
        try
        {
            if (want) UsePinpoint();
            else RestoreFocusArea();
        }
        catch (InvalidDataException e) { Message = $"{(want ? "pinpoint focus" : "restoring focus area")}: {e.Message}"; }
    }
}
