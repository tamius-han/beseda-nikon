using Godot;

// Button prompts under the position mode title (addons/button_prompts_for_godot)
public partial class Main
{
    // the addon reads InputMap actions, so mirror our own bindings into it
    void PromptAction(string name, string binding)
    {
        if (InputMap.HasAction(name)) InputMap.EraseAction(name);
        InputMap.AddAction(name);
        InputMap.ActionAddEvent(name, new InputEventKey { Keycode = (Key)binds.Keys[binding] });
        int code = binds.Pad[binding];
        InputMap.ActionAddEvent(name, code >= 100
            ? new InputEventJoypadMotion { Axis = (JoyAxis)(code - 100), AxisValue = 1 }
            : new InputEventJoypadButton { ButtonIndex = (JoyButton)code });
    }

    void ShowPrompts()
    {
        PromptAction("prompt_focus", "af");
        PromptAction("prompt_set", "shoot");
        PromptAction("prompt_remove", "auto");
        PromptAction("prompt_exit", "center");
        PromptAction("prompt_options", "menu");
        PromptAction("prompt_pull", "rotate");
        var label = marks.GetNode<RichTextLabel>("%Prompts");
        var focus = ManualFocus ? "L4 + stick" : "{prompt_focus}";
        var text = $"[center]{focus} focus    {{prompt_set}} set position    {{prompt_remove}} remove    {{prompt_options}} options    {{prompt_pull}} focus pull    {{prompt_exit}} exit set positions mode[/center]";
        label.Set("og_text", text);
        label.Set("actions", ManualFocus
            ? new Godot.Collections.Array { "prompt_set", "prompt_remove", "prompt_options", "prompt_pull", "prompt_exit" }
            : new Godot.Collections.Array { "prompt_focus", "prompt_set", "prompt_remove", "prompt_options", "prompt_pull", "prompt_exit" });
        label.Call("_on_switch_controller", 0, 0); // draw now, without waiting for a device change
    }
}
