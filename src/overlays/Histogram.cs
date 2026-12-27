using Godot;
using System;
using System.Linq;

public partial class Histogram : Control
{
    int[] bins = new int[128];

    public void Feed(Image image)
    {
        var copy = (Image)image.Duplicate();
        copy.Resize(160, 120, Image.Interpolation.Nearest);
        copy.Convert(Image.Format.L8);
        bins = new int[128];
        foreach (var v in copy.GetData()) bins[v / 2]++;
        QueueRedraw();
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(0, 0, 256, 100), new Color(0, 0, 0, 0.6f));
        float top = Math.Max(1, bins.Max());
        for (int i = 0; i < bins.Length; i++)
            DrawRect(new Rect2(i * 2, 100, 2, -100 * bins[i] / top), Colors.White);
    }
}
