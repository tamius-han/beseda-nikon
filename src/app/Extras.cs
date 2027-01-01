using Godot;
using System;

// ghost image over the preview
public partial class Main
{
    TextureRect ghost;
    FileDialog ghostFile;
    LevelOverlay level;

    void SetupExtras()
    {
        var ui = GetNode("UI");
        ui.AddChild(ghost = new TextureRect { Visible = false, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = new Color(1, 1, 1, 0.4f), MouseFilter = Control.MouseFilterEnum.Ignore });
        ui.MoveChild(ghost, 0);
        ui.AddChild(level = new LevelOverlay());
        ui.MoveChild(level, 1);
        ui.AddChild(ghostFile = new FileDialog { FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
            Size = new Vector2I(900, 600), Filters = ["*.jpg,*.jpeg,*.png ; Images"] });
        ghostFile.FileSelected += file => ShowGhost(Image.LoadFromFile(file));
        menu.Ghost = choice =>
        {
            menu.Toggle();
            if (choice == 0) ghost.Texture = null;
            else if (choice == 1)
            {
                if (System.IO.Directory.Exists(cam.SaveTo)) ghostFile.CurrentDir = cam.SaveTo;
                ghostFile.PopupCentered();
            }
            else
            {
                gallery.Pick = handle => cam.Commands.Enqueue(("ghost", [handle]));
                OpenGallery();
            }
        };
    }

    void ShowGhost(Image img)
    {
        if (img != null && !img.IsEmpty()) ghost.Texture = ImageTexture.CreateFromImage(img);
        else cam.Message = "could not load the ghost image";
    }

    void UpdateExtras()
    {
        if (cam.GhostJpeg is { } jpeg)
        {
            cam.GhostJpeg = null;
            var img = new Image();
            ShowGhost(img.LoadJpgFromBuffer(jpeg) == Error.Ok ? img : null);
        }
        ghost.Visible = ghost.Texture != null && zoom == 0 && !gallery.Visible;
        ghost.Size = pictureSize;
        ghost.Position = (GetViewportRect().Size - pictureSize) / 2;
        cam.WantLevel = level.Visible = side.Get("level", 0) == 1 && !gallery.Visible;
        cam.CameraControl = side.Get("controlMode", 0) == 1;
        if (level.Visible) level.Update(cam.Angles);
    }
}
