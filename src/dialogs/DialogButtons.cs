using Godot;

// Shared look of dialog buttons: an outline, and the pad button icon before the text
public static class DialogButtons
{
    public static bool UsingPad; // the last input came from a controller

    public static void Track(InputEvent e)
    {
        if (e is InputEventJoypadButton || e is InputEventJoypadMotion m && Mathf.Abs(m.AxisValue) > 0.5f) UsingPad = true;
        else if (e is InputEventKey or InputEventMouseButton) UsingPad = false;
    }

    // colours the outline and text only, so that the icon keeps its own colours
    public static void Outline(Button button, Color color)
    {
        var box = new StyleBoxFlat { BgColor = new Color(0.16f, 0.16f, 0.16f), BorderColor = color };
        box.SetBorderWidthAll(3);
        box.SetCornerRadiusAll(6);
        box.SetContentMarginAll(12);
        foreach (var state in new[] { "normal", "hover", "pressed" }) button.AddThemeStyleboxOverride(state, box);
        foreach (var state in new[] { "font_color", "font_hover_color", "font_pressed_color" }) button.AddThemeColorOverride(state, color);
        button.AddThemeConstantOverride("h_separation", 12);
    }

    // code: a Bindings pad code. No icon for keyboard users, or buttons without a picture
    public static void SetIcon(Button button, int code) => button.Icon = UsingPad ? Picture(button, code) : null;

    // cut out of the addon's sheet for the connected kind of controller
    public static Texture2D Picture(Node from, int code)
    {
        var manager = from.GetNode("/root/button_prompts_manager");
        var pads = Input.GetConnectedJoypads();
        var name = pads.Count > 0 ? Input.GetJoyName(pads[0]) : "";
        int type = manager.Call("get_controller_type", name).AsInt32(); // also picks the frame map
        // same order as SUPPORTED_CONTROLLERS in the addon
        string[] sheets = { "dualsense", "dualshock_4", "dualshock_3", "xbox_series", "xbox_one", "xbox_360", "steam_deck", "nintendo_switch" };
        var textures = manager.Get("textures").AsGodotDictionary();
        var frames = manager.Get("buttons").AsGodotDictionary();
        var key = code switch { 104 => "left-trigger", 105 => "right-trigger", _ => code.ToString() };
        if (!textures.ContainsKey(sheets[type]) || !frames.ContainsKey(key)) return null;
        var sheet = textures[sheets[type]].AsGodotDictionary();
        int frame = frames[key].AsInt32(), columns = sheet["Hframes"].AsInt32();
        return new AtlasTexture
        {
            Atlas = sheet["image"].As<Texture2D>(),
            Region = new Rect2(frame % columns * 100, frame / columns * 100, 100, 100)
        };
    }
}
