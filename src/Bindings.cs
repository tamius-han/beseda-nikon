using Godot;
using System.Collections.Generic;
using System.Linq;

// Controller codes are JoyButton values, or 100 + axis for the triggers
public class Bindings
{
    public readonly Dictionary<string, int> Pad = new()
    { {"shoot",0}, {"center",1}, {"auto",2}, {"rotate",3}, {"side",4}, {"quit",6}, {"out",9}, {"in",10}, {"mf",17}, {"menu",104}, {"af",105} };
    public readonly Dictionary<string, int> Keys = new[]
    { ("shoot",Key.Space), ("center",Key.C), ("auto",Key.X), ("rotate",Key.R), ("side",Key.Q), ("gallery",Key.G), ("quit",Key.Escape),
      ("out",Key.Minus), ("in",Key.Equal), ("mf",Key.M), ("menu",Key.Tab), ("af",Key.F) }.ToDictionary(p => p.Item1, p => (int)p.Item2);
    readonly HashSet<JoyAxis> pulled = new();

    public int PadCode(InputEvent e)
    {
        if (e is InputEventJoypadButton { Pressed: true } b) return (int)b.ButtonIndex;
        if (e is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight } m)
        {
            if (m.AxisValue > 0.6f && pulled.Add(m.Axis)) return 100 + (int)m.Axis;
            if (m.AxisValue < 0.3f) pulled.Remove(m.Axis);
        }
        return -1;
    }

    public static int KeyCode(InputEvent e) => e is InputEventKey { Pressed: true, Echo: false } k ? (int)k.Keycode : -1;

    public string Action(int pad, int key) =>
        Pad.FirstOrDefault(p => p.Value == pad).Key ?? Keys.FirstOrDefault(p => p.Value == key).Key;

    public bool Held(string a) => Input.IsKeyPressed((Key)Keys[a]) || Input.GetConnectedJoypads().Any(d =>
        Pad[a] >= 100 ? Input.GetJoyAxis(d, (JoyAxis)(Pad[a] - 100)) > 0.5f : Input.IsJoyButtonPressed(d, (JoyButton)Pad[a]));

    // swap with whoever had the code, so nothing is left unbound
    public static void Assign(Dictionary<string, int> map, string action, int code)
    {
        var other = map.FirstOrDefault(p => p.Value == code).Key;
        if (other != null) map[other] = map[action];
        map[action] = code;
    }

    public static string PadName(int c) => c switch
    {
        0 => "A", 1 => "B", 2 => "X", 3 => "Y", 4 => "View", 6 => "Start", 7 => "L3", 8 => "R3", 9 => "L1", 10 => "R1",
        16 => "R4", 17 => "L4", 18 => "R5", 19 => "L5", 104 => "L2", 105 => "R2", _ => $"Button {c}"
    };
}
