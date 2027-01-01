using Godot;
using System;

// ghost image over the preview
public partial class Main
{
    TextureRect ghost;
    FileDialog ghostFile;
    LevelOverlay level;
    // the ghost image is for this session only
    string ghostName = "", pendingName = "";
    bool ghostOn;

    void SetupExtras()
    {
        var ui = GetNode("UI");
        ui.AddChild(ghost = new TextureRect { Visible = false, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore });
        ui.MoveChild(ghost, 0);
        ui.AddChild(level = new LevelOverlay());
        ui.MoveChild(level, 1);
        ui.AddChild(ghostFile = new FileDialog { FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
            Size = new Vector2I(900, 600), Filters = ["*.jpg,*.jpeg,*.png ; Images"] });
        ghostFile.FileSelected += file => { ShowGhost(Image.LoadFromFile(file), file.GetFile()); side.ShowGhostPage(); };
        ghostFile.Canceled += side.ShowGhostPage;
        side.GhostName = () => ghost.Texture == null ? "" : ghostName;
        side.GhostOn = () => ghostOn;
        side.GhostToggle = () => ghostOn = !ghostOn;
        side.GhostSelect = () =>
        {
            side.Toggle();
            dialog.Choose("Select image source", "This device", "Camera gallery", () =>
            {
                if (System.IO.Directory.Exists(cam.SaveTo)) ghostFile.CurrentDir = cam.SaveTo;
                // a moment later, so that a second copy of the press does not reach the picker
                GetTree().CreateTimer(0.3).Timeout += () => ghostFile.PopupCentered();
            }, () =>
            {
                OpenGallery();
                gallery.Pick = (handle, name) =>
                {
                    pendingName = name;
                    cam.Commands.Enqueue(("ghost", [handle]));
                };
            });
        };
    }

    void ShowGhost(Image img, string name)
    {
        if (img == null || img.IsEmpty()) { cam.Message = "could not load the ghost image"; return; }
        ghost.Texture = ImageTexture.CreateFromImage(img);
        ghostName = name;
        ghostOn = true;
    }

    void ClearGhost()
    {
        ghost.Texture = null;
        ghostOn = false;
        side.ShowGhostPage();
    }

    void UpdateExtras()
    {
        if (cam.GhostJpeg is { } jpeg)
        {
            cam.GhostJpeg = null;
            var img = new Image();
            ShowGhost(img.LoadJpgFromBuffer(jpeg) == Error.Ok ? img : null, pendingName);
            if (side.Visible && side.OnGhostPage) side.ShowGhostPage();
        }
        ghost.Modulate = new Color(1, 1, 1, side.Get("ghostOpacity", 40) / 100f);
        ghost.Visible = ghostOn && ghost.Texture != null && zoom == 0 && !gallery.Visible;
        ghost.Size = pictureSize;
        ghost.Position = (GetViewportRect().Size - pictureSize) / 2;
        cam.WantLevel = level.Visible = side.Get("level", 0) == 1 && !gallery.Visible;
        cam.CameraControl = side.Get("controlMode", 0) == 1;
        if (level.Visible) level.Update(cam.Angles);
    }
}
