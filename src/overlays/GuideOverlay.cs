using Godot;
using System;
using System.Collections.Generic;

// Composition guides and safe/crop zones, drawn over the live view picture
public partial class GuideOverlay : Control
{
    public static readonly string[] Guides =
        ["Off", "Rule of thirds", "Golden ratio", "Golden triangles", "Diagonals", "Centre cross", "Grid 4 x 4"];

    public record Zone(string Name, float Long, float Short, int Colour);
    public static readonly Zone[] Zones =
    [
        new("1:1", 1, 1, 0), new("4:5", 5, 4, 1), new("4:3", 4, 3, 2), new("3:2", 3, 2, 3), new("16:9", 16, 9, 4),
        new("2.39:1", 2.39f, 1, 5), new("1.85:1", 1.85f, 1, 6), new("2:1", 2, 1, 7), new("5:7", 7, 5, 8),
        new("Custom", 0, 0, 9), // ratio set in the menu
    ];

    public static readonly (string Name, Color Colour)[] Palette =
    [
        ("Yellow", new("#ffd23f")), ("Teal", new("#3ecea8")), ("Pink", new("#ff6fb5")), ("Orange", new("#ff8c32")),
        ("Sky", new("#4cc9f0")), ("Lime", new("#a7e34b")), ("Violet", new("#a879ff")), ("Red", new("#ff4d4d")),
        ("Blue", new("#4f7cff")), ("White", new("#ffffff")),
    ];

    public Func<string, int, int> Setting; // saved value or fallback
    Rect2 frame; // the picture on screen

    public void Show(Rect2? picture)
    {
        Visible = picture != null;
        if (picture is { } p) frame = p;
        QueueRedraw();
    }

    // line ends of a guide inside a rectangle
    static IEnumerable<(Vector2, Vector2)> Lines(int guide, Rect2 r)
    {
        Vector2 At(float x, float y) => r.Position + r.Size * new Vector2(x, y);
        float[] cuts = guide switch { 1 => [1 / 3f, 2 / 3f], 2 => [0.382f, 0.618f], 6 => [0.25f, 0.5f, 0.75f], _ => [] };
        foreach (float c in cuts)
        {
            yield return (At(c, 0), At(c, 1));
            yield return (At(0, c), At(1, c));
        }
        if (guide == 3)
        {
            Vector2 from = At(0, 1), to = At(1, 0);
            yield return (from, to);
            foreach (var corner in new[] { At(0, 0), At(1, 1) })
                yield return (corner, Foot(corner, from, to));
        }
        if (guide == 4) { yield return (At(0, 0), At(1, 1)); yield return (At(0, 1), At(1, 0)); }
        if (guide == 5) { yield return (At(0.5f, 0), At(0.5f, 1)); yield return (At(0, 0.5f), At(1, 0.5f)); }
    }

    static Vector2 Foot(Vector2 p, Vector2 a, Vector2 b) => a + (b - a) * ((p - a).Dot(b - a) / (b - a).LengthSquared());

    // where a zone can be placed: the centre first, then where the guide's lines cross
    public static List<Vector2> Positions(int guide, Vector2 size)
    {
        var list = new List<Vector2> { new(0.5f, 0.5f) };
        if (guide == 3)
        {
            foreach (var corner in new[] { Vector2.Zero, size })
                list.Add(Foot(corner, new(0, size.Y), new(size.X, 0)) / size);
            return list;
        }
        // without a guide, the thirds are used
        float[] cuts = guide switch { 0 or 1 => [1 / 3f, 2 / 3f], 2 => [0.382f, 0.618f], 6 => [0.25f, 0.5f, 0.75f], _ => [] };
        foreach (float y in cuts)
            foreach (float x in cuts)
                if (x != 0.5f || y != 0.5f) list.Add(new(x, y));
        return list;
    }

    public static readonly string[] Alignments =
        ["Center", "Guide: top left", "Guide: top right", "Guide: bottom left", "Guide: bottom right"];

    // The point a zone is aligned on, as a fraction of a rectangle: the centre, or where the
    // guide's lines cross in that quarter. A guide without a crossing there gets the third.
    static Vector2 Anchor(int guide, Vector2 size, int align)
    {
        if (align == 0) return new(0.5f, 0.5f);
        bool right = align is 2 or 4, bottom = align >= 3;
        foreach (var p in Positions(guide, size))
            if (p.X != 0.5f && p.Y != 0.5f && p.X > 0.5f == right && p.Y > 0.5f == bottom) return p;
        return new(right ? 2 / 3f : 1 / 3f, bottom ? 2 / 3f : 1 / 3f);
    }

    float width = 1; // thickness of the line being drawn

    // with a half transparent black pixel on either side
    void Line(Vector2 a, Vector2 b, Color colour)
    {
        var side = (b - a).Orthogonal().Normalized() * (width + 1) / 2;
        var shade = new Color(0, 0, 0, 0.5f * colour.A);
        DrawLine(a + side, b + side, shade, 1);
        DrawLine(a - side, b - side, shade, 1);
        DrawLine(a, b, colour, width);
    }

    // the same for a rectangle, with closed corners
    void Box(Rect2 r, Color colour)
    {
        var shade = new Color(0, 0, 0, 0.5f * colour.A);
        DrawRect(r.Grow((width + 1) / 2), shade, false, 1);
        DrawRect(r.Grow(-(width + 1) / 2), shade, false, 1);
        DrawRect(r, colour, false, width);
    }

    // A zone is placed so that the alignment point of its own guide lands on the same
    // point of the picture's guide. Only where the two shapes cannot meet at full size
    // (golden triangles) is the zone made smaller.
    static Rect2 Place(Rect2 picture, Vector2 size, int guide, int align)
    {
        Vector2 target = Anchor(guide, picture.Size, align) * picture.Size, own = Anchor(guide, size, align) * size;
        float scale = 1;
        for (int axis = 0; axis < 2; axis++)
        {
            if (own[axis] > 0.01f) scale = Math.Min(scale, target[axis] / own[axis]);
            if (size[axis] - own[axis] > 0.01f) scale = Math.Min(scale, (picture.Size[axis] - target[axis]) / (size[axis] - own[axis]));
        }
        return new Rect2(picture.Position + target - own * scale, size * scale);
    }

    public override void _Draw()
    {
        if (Setting == null) return;
        width = Math.Clamp(Setting("lineWidth", 1), 1, 8);
        int guide = Math.Clamp(Setting("guide", 0), 0, Guides.Length - 1);
        foreach (var (a, b) in Lines(guide, frame)) Line(a, b, Colors.White);

        // zones have their own thicknesses, the same for all of them
        float outline = Math.Clamp(Setting("zoneOutline", (int)width), 1, 8);
        float guideLine = Math.Clamp(Setting("zoneGuideLine", (int)width), 1, 8);
        bool zoneGuides = Setting("zoneGuides", 0) == 1;
        float opacity = Setting("zoneOpacity", 50) / 100f;

        bool portrait = frame.Size.Y > frame.Size.X; // zones turn with the picture
        foreach (var zone in Zones)
        {
            string key = "zone" + zone.Name;
            if (Setting(key, 0) != 1) continue;
            float w = zone.Long, h = zone.Short;
            if (w == 0) (w, h) = (Setting("zoneWidth", 7), Setting("zoneHeight", 3));
            float aspect = Math.Max(w, h) / Math.Min(w, h);
            if (portrait) aspect = 1 / aspect;
            var size = new Vector2(Math.Min(frame.Size.X, frame.Size.Y * aspect), 0);
            size.Y = size.X / aspect;
            var box = Place(frame, size, guide, Math.Clamp(Setting("zoneAlign", 0), 0, Alignments.Length - 1));
            var colour = Palette[Math.Clamp(Setting(key + "Colour", zone.Colour), 0, Palette.Length - 1)].Colour;

            width = guideLine;
            if (zoneGuides)
                foreach (var (a, b) in Lines(guide, box))
                    Line(a, b, colour with { A = opacity });
            width = outline;
            Box(box.Grow(-(width / 2 + 1)), colour); // stays visible along the edge of the picture
        }
    }
}
