using System.Linq;
using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Photos on the camera: a grid, and one picture at a time with zoom and pan
public partial class Gallery : Control
{
    class Cell
    {
        public Photo Photo;
        public ImageTexture Thumb;
    }

    const float Gap = 12, Top = 56;
    Camera cam;
    Browse browse;
    readonly List<Cell> cells = new();
    int selected, firstRow, messages;
    ulong messageAt; // results of downloads and deletions show for a while
    Vector2 held;
    double wait;

    // full view
    Cell viewing;
    Task<Image> decoding;
    ImageTexture full;
    bool failed;
    float zoom = 1;
    Vector2 centre = new(0.5f, 0.5f); // part of the picture in mid screen, 0..1

    public void Init(Camera camera) => cam = camera;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        TextureFilter = TextureFilterEnum.LinearWithMipmaps;
        ClipContents = true;
        Hide();
    }

    public void Open()
    {
        cells.Clear();
        cam.Deleted.Clear(); // the new listing is already up to date
        messages = cam.MessageCount;
        messageAt = 0;
        selected = firstRow = 0;
        held = Vector2.Zero;
        CloseFull();
        browse = new Browse { Wanted = Columns * Rows };
        cam.Gallery = browse;
        Show();
    }

    public void Close()
    {
        Pick = null;
        CloseFull();
        cam.Gallery = null;
        browse = null;
        cells.Clear(); // the card may change before the next visit
        Hide();
    }

    int Columns => Math.Max(2, (int)(Size.X / 300));
    float CellWidth => (Size.X - Gap) / Columns - Gap;
    float CellHeight => CellWidth * 2 / 3 + 30; // picture and its name
    int Rows => Math.Max(1, (int)((Size.Y - Top) / (CellHeight + Gap)));

    // the photo that X and Y act on
    public Photo Current => cells.Count > 0 ? (viewing ?? cells[selected]).Photo : null;

    // drop deleted photos; in the photo view the neighbour takes its place
    void Remove(uint handle)
    {
        int at = cells.FindIndex(c => c.Photo.Handle == handle);
        if (at < 0) return;
        bool wasViewed = viewing?.Photo.Handle == handle;
        cells.RemoveAt(at);
        if (at < selected || selected >= cells.Count) selected = Math.Max(0, selected - 1);
        if (!wasViewed) return;
        if (cells.Count == 0) CloseFull();
        else ShowSelected();
    }

    public Action<uint, string> Pick; // set: the next accept chooses instead of viewing

    public void Accept()
    {
        if (viewing != null || cells.Count == 0) return;
        if (Pick is { } pick) // choosing a ghost image
        {
            pick(cells[selected].Photo.Handle, cells[selected].Photo.Name);
            Close();
            return;
        }
        ResetZoom();
        ShowSelected();
    }

    // previous (-1) or next (+1) picture, keeping zoom and position; no wrapping
    public void Flip(int by)
    {
        int to = selected + by;
        if (viewing == null || to < 0 || to >= cells.Count) return;
        selected = to;
        ShowSelected();
    }

    void ShowSelected()
    {
        viewing = cells[selected];
        (decoding, full, failed) = (null, null, false);
        browse.Full = null;
        browse.Percent = 0;
        browse.Open = viewing.Photo.Handle;
    }

    public void Back()
    {
        if (viewing == null) return; // only View leaves the gallery
        if (zoom > 1) ResetZoom();
        else CloseFull();
    }

    void ResetZoom()
    {
        zoom = 1;
        centre = new(0.5f, 0.5f);
    }

    void CloseFull()
    {
        if (browse != null) { browse.Open = 0; browse.Full = null; }
        viewing = null;
        decoding = null;
        full = null;
        failed = false;
    }

    public void Zoom(int by)
    {
        if (viewing == null || Shown is not { } picture) return;
        // up to twice the picture's own pixels
        float max = Math.Max(4, 2 / Fit(picture));
        // a zoom carried over from another picture may already be past the limit
        zoom = by > 0 ? Math.Min(zoom * 1.5f, Math.Max(max, zoom)) : Math.Max(zoom / 1.5f, 1);
        centre = Clamped(picture);
    }

    ImageTexture Shown => full ?? viewing?.Thumb;

    // scale at which the whole picture fits the screen
    float Fit(Texture2D t) => Math.Min(Size.X / t.GetWidth(), Size.Y / t.GetHeight());

    // no empty border while the picture is bigger than the screen
    // centre itself is kept when flipping, even past the edge of a picture of another shape
    Vector2 Clamped(Texture2D t)
    {
        var half = Size / (t.GetSize() * Fit(t) * zoom) / 2;
        return new(half.X >= 0.5f ? 0.5f : Math.Clamp(centre.X, half.X, 1 - half.X),
            half.Y >= 0.5f ? 0.5f : Math.Clamp(centre.Y, half.Y, 1 - half.Y));
    }

    static Image Decode(byte[] jpeg, int orientation, int maxWidth)
    {
        var img = new Image();
        if (jpeg == null || img.LoadJpgFromBuffer(jpeg) != Error.Ok) return null;
        if (maxWidth > 0 && img.GetWidth() > maxWidth)
            img.Resize(maxWidth, img.GetHeight() * maxWidth / img.GetWidth());
        if (orientation == 3) img.Rotate180();
        else if (orientation == 6) img.Rotate90(ClockDirection.Clockwise);
        else if (orientation == 8) img.Rotate90(ClockDirection.Counterclockwise);
        img.GenerateMipmaps();
        return img;
    }

    // called every frame while open; spot is the right stick and WASD
    public void Step(double delta, Vector2 spot)
    {
        Receive();
        while (cam.Deleted.TryDequeue(out var gone)) Remove(gone);
        if (cam.MessageCount != messages) (messages, messageAt) = (cam.MessageCount, Time.GetTicksMsec());
        var v = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down", 0.2f);
        if (viewing != null)
        {
            // only the sticks pan: the D-pad changes picture
            var stick = Vector2.Zero;
            foreach (int pad in Input.GetConnectedJoypads())
            {
                var left = new Vector2(Input.GetJoyAxis(pad, JoyAxis.LeftX), Input.GetJoyAxis(pad, JoyAxis.LeftY));
                if (left.Length() > 0.2f) stick += left;
            }
            var move = (stick + spot).LimitLength(1);
            if (move != Vector2.Zero && Shown is { } t)
            {
                centre = Clamped(t) + move * Size.X * 0.8f * (float)delta / (t.GetSize() * Fit(t) * zoom);
                centre = Clamped(t);
            }
            held = v; // a stick still pushed on return must not jump at once
            wait = 0.35;
        }
        else
        {
            var dir = v.Length() < 0.3f ? Vector2.Zero : Math.Abs(v.X) > Math.Abs(v.Y)
                ? new Vector2(Math.Sign(v.X), 0) : new Vector2(0, Math.Sign(v.Y));
            wait -= delta;
            if (dir != Vector2.Zero && (dir != held || wait <= 0))
            {
                wait = dir != held ? 0.35 : Mathf.Lerp(0.3f, 0.08f, Math.Min(v.Length(), 1f));
                Move((int)dir.X + (int)dir.Y * Columns);
            }
            held = dir;
        }
        // keep the selection on screen, and one row loaded beyond it
        firstRow = Math.Clamp(firstRow, Math.Max(0, selected / Columns - Rows + 1), selected / Columns);
        if (browse != null) browse.Wanted = (firstRow + Rows + 1) * Columns;
        QueueRedraw();
    }

    void Move(int by)
    {
        if (cells.Count == 0) return;
        int to = selected + by;
        // moving down into a shorter last row goes to its end
        if (to >= cells.Count && by > 1 && selected / Columns < (cells.Count - 1) / Columns) to = cells.Count - 1;
        if (to >= 0 && to < cells.Count) selected = to;
    }

    void Receive()
    {
        if (browse == null) return;
        // a few per frame, so decoding never stalls input
        for (int n = 0; n < 2 && browse.Loaded.TryDequeue(out var photo); n++)
        {
            var img = Decode(photo.Thumb, photo.Orientation, 400);
            var cell = new Cell { Photo = photo, Thumb = img == null ? null : ImageTexture.CreateFromImage(img) };
            // newest first; the date corrects any surprises in handle order
            int at = cells.FindIndex(c => string.CompareOrdinal(c.Photo.Date, photo.Date) < 0);
            if (at < 0) at = cells.Count;
            cells.Insert(at, cell);
            // stay on the same photo, except at the very start of the list
            if (viewing != null) selected = cells.IndexOf(viewing);
            else if (at <= selected && selected > 0) selected++;
        }
        if (viewing == null || full != null || failed) return;
        var got = browse.Full;
        if (decoding == null && got != null && got.Handle == viewing.Photo.Handle)
        {
            int orientation = viewing.Photo.Orientation;
            if (got.Jpeg == null) failed = true;
            else decoding = Task.Run(() => Decode(got.Jpeg, orientation, 0));
        }
        if (decoding is { IsCompleted: true })
        {
            var img = decoding.IsCompletedSuccessfully ? decoding.Result : null;
            decoding = null;
            if (img == null) failed = true;
            else full = ImageTexture.CreateFromImage(img);
        }
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Colors.Black);
        if (browse == null) return;
        var font = ThemeDB.FallbackFont;
        void Text(Vector2 at, string text, float width = -1, HorizontalAlignment align = HorizontalAlignment.Left, int size = 24) =>
            DrawString(font, at, text, align, width, size);
        void Notice(string text) => Text(new Vector2(0, Size.Y / 2), text, Size.X, HorizontalAlignment.Center, 30);

        if (viewing != null)
        {
            if (Shown is { } t)
            {
                var size = t.GetSize() * Fit(t) * zoom;
                DrawTextureRect(t, new Rect2(Size / 2 - Clamped(t) * size, size), false);
            }
            DrawRect(new Rect2(0, Size.Y - 40, Size.X, 40), new Color(0, 0, 0, 0.6f));
            var state = cam.Status != "" ? cam.Status : failed ? "could not load the full picture"
                : full != null ? $"{zoom:0.#}x" : decoding != null || browse.Full != null ? "opening..." : $"loading {browse.Percent}%";
            Text(new Vector2(12, Size.Y - 12), $"{viewing.Photo.Name}   {When(viewing.Photo.Date)}   {state}  ");
            Hints(Size.Y - 12, ("auto", "X", "delete"), ("rotate", "R", "save"), ("center", "C", zoom > 1 ? "unzoom" : "back"));
            DrawJobs();
            return;
        }

        Text(new Vector2(Gap, 36), cells.Count == 0 ? "Gallery" : $"Gallery   {selected + 1}/{cells.Count}{(browse.Done ? "" : "+")}");
        var problem = cam.Status != "" ? cam.Status : browse.Error;
        if (problem == "") Hints(36, ("auto", "X", "delete"), ("rotate", "R", "save"));
        else Text(new Vector2(0, 36), problem, Size.X - Gap, HorizontalAlignment.Right);
        if (cells.Count == 0) Notice(browse.Done ? "No photos on the card" : "Loading...");
        int columns = Columns;
        float w = CellWidth, h = CellHeight;
        for (int i = firstRow * columns; i < cells.Count && i < (firstRow + Rows + 1) * columns; i++)
        {
            var at = new Vector2(Gap + i % columns * (w + Gap), Top + (i / columns - firstRow) * (h + Gap));
            var box = new Rect2(at, new Vector2(w, h - 30));
            DrawRect(new Rect2(at, new Vector2(w, h)), new Color(0.08f, 0.08f, 0.08f));
            if (cells[i].Thumb is { } t)
            {
                var size = t.GetSize() * Math.Min(box.Size.X / t.GetWidth(), box.Size.Y / t.GetHeight());
                DrawTextureRect(t, new Rect2(box.GetCenter() - size / 2, size), false);
            }
            Text(at + new Vector2(6, h - 8), cells[i].Photo.Name, w - 12, HorizontalAlignment.Left, 20);
            if (i == selected) DrawRect(new Rect2(at, new Vector2(w, h)), new Color(0.4f, 0.7f, 1), false, 5);
        }
        DrawJobs();
    }

    public Func<string, Texture2D> Hint; // the button picture for an action, null for keyboards

    // button hints, against the right edge
    void Hints(float baseline, params (string Action, string Key, string Label)[] hints)
    {
        var font = GetThemeDefaultFont();
        float x = Size.X - Gap;
        foreach (var (action, key, label) in hints.Reverse())
        {
            var icon = Hint?.Invoke(action);
            var text = icon == null ? $"{key} {label}" : label;
            x -= font.GetStringSize(text, fontSize: 24).X;
            DrawString(font, new Vector2(x, baseline), text, fontSize: 24);
            if (icon != null) DrawTextureRect(icon, new Rect2(x -= 36, baseline - 24, 32, 32), false);
            x -= 24;
        }
    }

    // progress or the latest result, in a strip above the bottom bar
    void DrawJobs()
    {
        var text = cam.Jobs.IsEmpty ? "" : cam.JobText;
        if (text == "" && messageAt > 0 && Time.GetTicksMsec() - messageAt < 5000) text = cam.Message;
        if (text == "") return;
        DrawRect(new Rect2(0, Size.Y - 80, Size.X, 40), new Color(0.1f, 0.2f, 0.4f, 0.9f));
        DrawString(ThemeDB.FallbackFont, new Vector2(12, Size.Y - 52), text, HorizontalAlignment.Left, Size.X - 24, 24);
    }

    static string When(string d) => d.Length < 15 ? "" : $"{d[..4]}-{d[4..6]}-{d[6..8]} {d[9..11]}:{d[11..13]}";
}
