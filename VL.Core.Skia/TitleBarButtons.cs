#nullable enable
using SkiaSharp;
using System;
using VL.Core.Windowing;

namespace VL.Skia;

/// <summary>The colours of the caption buttons <see cref="TitleBarButtons"/> draws.</summary>
/// <param name="Glyph">The symbols: line, square, cross.</param>
/// <param name="Background">Behind a button the mouse is not over (transparent: nothing is drawn).</param>
/// <param name="Hover">Behind the minimize and the maximize button under the mouse.</param>
/// <param name="CloseHover">Behind the close button under the mouse.</param>
/// <param name="RestoreFill">Fills the front square of the restore symbol, so that the lines of the back one do not show through it; null: not filled.</param>
public readonly record struct TitleBarButtonStyle(SKColor Glyph, SKColor Background, SKColor Hover, SKColor CloseHover, SKColor? RestoreFill)
{
    /// <summary>Over the content of a window of a patch: white symbols on a translucent gray at rest and a brighter gray under the mouse, visible on dark and on light content.</summary>
    public static TitleBarButtonStyle Overlay { get; } = new(SKColors.White, new(60, 60, 60, 90), new(170, 170, 170, 140), new(170, 170, 170, 140), null);
}

/// <summary>
/// Draws the caption buttons of a title bar that the content covers (<see cref="IWindowTitleBar"/>): minimize, maximize or restore, close. The one drawing of them: the windows of a patch
/// (<see cref="TitleBarButtonStyle.Overlay"/>, only while the mouse is over a button) and the main window of vvvv.exe (its colours, always).
/// </summary>
/// <remarks>
/// The symbols are 10 DIP and their lines one pixel at every scaling, set on whole pixels as the Windows Forms drawing of vvvv.exe did (<c>Graphics.DrawRectangle</c> and <c>DrawLine</c> with a pen
/// of one pixel: a square of n pixels covers n + 1 columns and rows, a line includes both ends), so that the editor looks the same as before.
/// </remarks>
public static class TitleBarButtons
{
    /// <summary>Draws the buttons if the title bar says they are needed now (<see cref="IWindowTitleBar.ShouldDrawButtons"/>), in <see cref="TitleBarButtonStyle.Overlay"/>.</summary>
    /// <param name="canvas">The canvas of the client area, in pixels.</param>
    /// <param name="titleBar">Where the buttons are and which one is under the mouse.</param>
    /// <param name="isMaximized">Draws the restore symbol instead of the maximize symbol.</param>
    /// <param name="scaling">Pixels per DIP of the window.</param>
    public static void Paint(SKCanvas canvas, IWindowTitleBar titleBar, bool isMaximized, float scaling)
    {
        if (!titleBar.ShouldDrawButtons)
            return;
        Paint(canvas, titleBar.MinimizeButton, titleBar.MaximizeButton, titleBar.CloseButton, isMaximized, scaling, TitleBarButtonStyle.Overlay);
    }

    /// <summary>Draws the three buttons.</summary>
    /// <param name="canvas">The canvas the bounds of the buttons are in, in pixels.</param>
    /// <param name="minimize">The minimize button.</param>
    /// <param name="maximize">The maximize (restore) button.</param>
    /// <param name="close">The close button.</param>
    /// <param name="isMaximized">Draws the restore symbol instead of the maximize symbol.</param>
    /// <param name="scaling">Pixels per DIP of the window.</param>
    /// <param name="style">The colours.</param>
    public static void Paint(SKCanvas canvas, TitleBarButton minimize, TitleBarButton maximize, TitleBarButton close, bool isMaximized, float scaling, TitleBarButtonStyle style)
    {
        int icon = ToPixels(10, scaling);
        using var paint = new SKPaint { IsStroke = false, IsAntialias = false };

        void Fill(SKColor color, int x, int y, int width, int height)
        {
            if (color.Alpha == 0)
                return;
            paint.Color = color;
            canvas.DrawRect(SKRect.Create(x, y, width, height), paint);
        }
        // The outline of a square of size pixels: size + 1 columns and rows
        void Square(int x, int y, int size)
        {
            Fill(style.Glyph, x, y, size + 1, 1);
            Fill(style.Glyph, x, y + size, size + 1, 1);
            Fill(style.Glyph, x, y + 1, 1, size - 1);
            Fill(style.Glyph, x + size, y + 1, 1, size - 1);
        }
        void Background(TitleBarButton button, SKColor hover)
        {
            var b = button.Bounds;
            Fill(button.IsHovered ? hover : style.Background, b.X, b.Y, b.Width, b.Height);
        }

        // Minimize: a horizontal line
        var m = minimize.Bounds;
        Background(minimize, style.Hover);
        Fill(style.Glyph, m.X + (m.Width - icon) / 2, m.Y + (m.Height - 1) / 2, icon, 1);

        // Maximize: a square, restore: a second one behind it, up and to the right
        var x = maximize.Bounds;
        Background(maximize, style.Hover);
        int left = x.X + (x.Width - icon) / 2, top = x.Y + (x.Height - icon) / 2;
        if (isMaximized)
        {
            var offset = ToPixels(2, scaling);
            Square(left + offset, top - offset, icon);
            if (style.RestoreFill is { } fill)
                Fill(fill, left, top, icon, icon);
        }
        Square(left, top, icon);

        // Close: a cross, both diagonals from corner to corner
        var c = close.Bounds;
        Background(close, style.CloseHover);
        int closeLeft = c.X + (c.Width - icon) / 2, closeTop = c.Y + (c.Height - icon) / 2;
        for (int i = 0; i <= icon; i++)
        {
            Fill(style.Glyph, closeLeft + i, closeTop + i, 1, 1);
            Fill(style.Glyph, closeLeft + i, closeTop + icon - i, 1, 1);
        }
    }

    // As Windows Forms rounds DIP to device units
    static int ToPixels(int dip, float scaling) => (int)Math.Round((double)scaling * dip);
}
