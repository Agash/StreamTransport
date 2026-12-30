namespace Agash.StreamTransport.Media;

/// <summary>Where a packed frame keeps its colour and alpha.</summary>
public static class AlphaLayouts
{
    /// <summary>Whether a layout packs colour and alpha into one opaque frame.</summary>
    /// <param name="layout">The layout.</param>
    /// <returns>True for the side-by-side and stacked packings.</returns>
    public static bool IsPacked(this AlphaLayout layout) =>
        layout is AlphaLayout.PackSideBySide or AlphaLayout.PackStacked;

    /// <summary>The unpacking that reverses a packing.</summary>
    /// <param name="layout">The packing.</param>
    /// <returns>Its reverse; <see cref="AlphaLayout.None"/> for a layout that is not a packing.</returns>
    public static AlphaLayout Unpacking(this AlphaLayout layout) =>
        layout switch
        {
            AlphaLayout.PackSideBySide => AlphaLayout.UnpackSideBySide,
            AlphaLayout.PackStacked => AlphaLayout.UnpackStacked,
            _ => AlphaLayout.None,
        };

    /// <summary>The size a packing makes of a colour picture.</summary>
    /// <param name="layout">The packing.</param>
    /// <param name="colour">The colour picture's size.</param>
    /// <returns>Twice as wide side by side, twice as tall stacked; the colour size otherwise.</returns>
    public static VideoSize PackedSize(this AlphaLayout layout, VideoSize colour) =>
        layout switch
        {
            AlphaLayout.PackSideBySide => colour with { Width = colour.Width * 2 },
            AlphaLayout.PackStacked => colour with { Height = colour.Height * 2 },
            _ => colour,
        };

    /// <summary>The colour picture's size in a packed frame.</summary>
    /// <param name="layout">The unpacking.</param>
    /// <param name="packed">The packed frame's size.</param>
    /// <returns>Half as wide side by side, half as tall stacked; the frame's size otherwise.</returns>
    public static VideoSize ColourSize(this AlphaLayout layout, VideoSize packed) =>
        layout switch
        {
            AlphaLayout.UnpackSideBySide or AlphaLayout.PackSideBySide => packed with
            {
                Width = packed.Width / 2,
            },
            AlphaLayout.UnpackStacked or AlphaLayout.PackStacked => packed with
            {
                Height = packed.Height / 2,
            },
            _ => packed,
        };
}
