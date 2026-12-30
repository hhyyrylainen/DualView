using DualView.Shared.Utils;

namespace DualView.Client.Components.Editing;

/// <summary>
///   A preview that the browser is showing
/// </summary>
/// <param name="Crop">The crop that was used to create this</param>
/// <param name="Width">Width of the cropped image in pixels</param>
/// <param name="Height">Height of the cropped image in pixels</param>
public readonly record struct LoadedPreview(CropValues Crop, int Width, int Height);
