using Windows.Graphics;

namespace ImageOptimizer.Services;

public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized)
{
    public bool IsValid => Width > 0 && Height > 0;

    public RectInt32 FitToWorkArea(RectInt32 workArea)
    {
        int width = Math.Min(Width, workArea.Width);
        int height = Math.Min(Height, workArea.Height);
        long x = Math.Clamp((long)X, workArea.X, (long)workArea.X + workArea.Width - width);
        long y = Math.Clamp((long)Y, workArea.Y, (long)workArea.Y + workArea.Height - height);
        return new RectInt32((int)x, (int)y, width, height);
    }
}
