namespace DualView.Shared.Utils;

public readonly record struct CropValues(int Left, int Top, int Right, int Bottom);

public static class CropUtils
{
    /// <summary>
    ///   Calculates the crop that leaves only the rectangle between two points
    /// </summary>
    /// <remarks>
    ///   <para>
    ///     A bit unusually in this app, the right crop is calculated from the full width, so if we remove some pixels
    ///     from the left, then the right crop doesn't affect anything until that value, so we need to calculate a real
    ///     crop value like this to get the expected result. The bottom crop works the same way with the top.
    ///   </para>
    /// </remarks>
    public static CropValues FromCorners(double startX, double startY, double endX, double endY, int width,
        int height)
    {
        var x1 = (int)Math.Min(startX, endX);
        var y1 = (int)Math.Min(startY, endY);
        var x2 = (int)Math.Max(startX, endX);
        var y2 = (int)Math.Max(startY, endY);

        var left = Math.Clamp(x1, 0, width);
        var top = Math.Clamp(y1, 0, height);

        return new CropValues(left, top, Math.Clamp(width - x2 + left, 0, width),
            Math.Clamp(height - y2 + top, 0, height));
    }
}
