using DualView.Shared.Utils;

namespace DualView.Shared.Tests.Utils.Tests;

public class CropUtilsTests
{
    [Theory]
    [InlineData(10, 20, 60, 70, 10, 20, 50, 50)]
    [InlineData(60, 70, 10, 20, 10, 20, 50, 50)]
    [InlineData(0, 0, 100, 100, 0, 0, 0, 0)]
    [InlineData(-5, -5, 50, 50, 0, 0, 50, 50)]
    [InlineData(10.9, 20.9, 60.9, 70.9, 10, 20, 50, 50)]
    [InlineData(50, 50, 500, 500, 50, 50, 0, 0)]
    public void CropUtils_FromCorners_Works(double startX, double startY, double endX, double endY, int left,
        int top, int right, int bottom)
    {
        Assert.Equal(new CropValues(left, top, right, bottom),
            CropUtils.FromCorners(startX, startY, endX, endY, 100, 100));
    }
}
