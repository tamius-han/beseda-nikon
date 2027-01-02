using Godot;
using System;

// A square that faces the camera when it is level, seen in perspective as it tilts
public partial class LevelOverlay : Control
{
    Vector3? angles; // roll, pitch, yaw in degrees

    public LevelOverlay()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public void Update(Vector3? now) { angles = now; QueueRedraw(); }

    public override void _Draw()
    {
        var centre = Size / 2;
        float s = Size.Y * 0.18f;
        var font = GetThemeDefaultFont();
        if (angles is not { } a)
        {
            DrawString(font, centre + new Vector2(-70, s + 30), "no level data", fontSize: 24);
            return;
        }
        bool level = Math.Abs(a.X) < 1 && Math.Abs(a.Y) < 1;
        var colour = level ? Colors.LimeGreen : Colors.Orange;
        var turn = new Basis(Vector3.Up, Mathf.DegToRad(a.Z)) * new Basis(Vector3.Right, Mathf.DegToRad(a.Y))
            * new Basis(Vector3.Back, Mathf.DegToRad(a.X));
        Vector2 Project(float x, float y)
        {
            var p = turn * new Vector3(x, y, 0);
            return centre + new Vector2(p.X, -p.Y) * s * 3 / Math.Max(0.5f, 3 - p.Z);
        }
        var corners = new[] { Project(-1, -1), Project(1, -1), Project(1, 1), Project(-1, 1), Project(-1, -1) };
        DrawRect(new Rect2(centre - new Vector2(s, s), new Vector2(2 * s, 2 * s)), new Color(1, 1, 1, 0.25f), false, 1);
        DrawPolyline(corners, colour, 3, true);
        DrawLine(Project(-1, 0), Project(1, 0), colour, 1);
        DrawLine(Project(0, -1), Project(0, 1), colour, 1);
        DrawString(font, centre + new Vector2(-s, s + 30), $"roll {a.X:0.0}°  pitch {a.Y:0.0}°  yaw {a.Z:0.0}°", fontSize: 22, modulate: colour);
    }
}
