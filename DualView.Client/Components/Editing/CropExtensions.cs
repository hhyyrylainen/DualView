using DualView.Shared.Models.DTO;
using DualView.Shared.Utils;

namespace DualView.Client.Components.Editing;

public static class CropExtensions
{
    public static CropValues GetCrop(this MediaFileDTO media)
    {
        return new CropValues(media.CropLeft, media.CropTop, media.CropRight, media.CropBottom);
    }

    /// <summary>
    ///   Creates a copy with a different crop
    /// </summary>
    public static ConfiguredMediaDTO WithCrop(this MediaFileDTO media, CropValues crop)
    {
        return new ConfiguredMediaDTO(media)
        {
            CropLeft = crop.Left,
            CropTop = crop.Top,
            CropRight = crop.Right,
            CropBottom = crop.Bottom,
        };
    }
}
