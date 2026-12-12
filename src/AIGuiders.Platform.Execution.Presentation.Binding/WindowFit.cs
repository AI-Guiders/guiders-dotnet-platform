// SPDX-License-Identifier: MIT
// Adapted from Zaneris/passenger (https://github.com/Zaneris/passenger)
// Copyright (c) 2026 Ted L

#nullable enable

namespace AIGuiders.Platform.Execution.Presentation.Binding;

/// <summary>
/// Cross-platform window-to-screen fitting math: keeps a window's client area no larger than the screen's working area
/// leaves inside its frame, down to its minimum size, and clamps its frame wholly onto the working area.
/// Sizes are in device-independent units; screen rectangles and positions are in physical pixels.
/// </summary>
public static class WindowFit
{
    /// <summary>A rectangle in physical screen pixels.</summary>
    public readonly record struct Box(int X, int Y, int Width, int Height)
    {
        public int Right => X + Width;

        public int Bottom => Y + Height;

        public long Area => Width > 0 && Height > 0 ? (long)Width * Height : 0;

        public Box Intersect(Box other)
        {
            int x1 = Math.Max(X, other.X);
            int y1 = Math.Max(Y, other.Y);
            int x2 = Math.Min(Right, other.Right);
            int y2 = Math.Min(Bottom, other.Bottom);
            return x2 > x1 && y2 > y1 ? new Box(x1, y1, x2 - x1, y2 - y1) : default;
        }

        public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
    }

    /// <summary>A window's fitted client size in DIPs and its frame's top-left corner in physical screen pixels.</summary>
    public readonly record struct Fitted(double Width, double Height, int X, int Y)
    {
        /// <summary>Whole window frame rectangle in screen pixels, given the chrome added around the client area.</summary>
        public Box Frame(double scaling, double frameWidth, double frameHeight)
        {
            double safeScale = scaling > 0 ? scaling : 1.0;
            return new(X, Y, Pixels(Width + frameWidth, safeScale), Pixels(Height + frameHeight, safeScale));
        }
    }

    /// <summary>
    /// Fit a window requesting <paramref name="wanted"/> (respecting <paramref name="least"/>) with chrome
    /// <paramref name="frame"/> inside <paramref name="area"/> at <paramref name="scaling"/> pixels per DIP:
    /// centred over <paramref name="over"/>, or kept near <paramref name="at"/> and clamped onto the area.
    /// </summary>
    public static Fitted Within(
        Box area,
        double scaling,
        (double Width, double Height) wanted,
        (double Width, double Height) least,
        (double Width, double Height) frame,
        Box over,
        (int X, int Y)? at = null)
    {
        double safeScale = scaling > 0 ? scaling : 1.0;
        double width = Math.Max(least.Width, Math.Min(wanted.Width, Math.Floor((area.Width / safeScale) - frame.Width)));
        double height = Math.Max(least.Height, Math.Min(wanted.Height, Math.Floor((area.Height / safeScale) - frame.Height)));
        int frameWidth = Pixels(width + frame.Width, safeScale);
        int frameHeight = Pixels(height + frame.Height, safeScale);
        (int x, int y) = at ?? (over.X + ((over.Width - frameWidth) / 2), over.Y + ((over.Height - frameHeight) / 2));
        return new Fitted(
            width,
            height,
            Math.Clamp(x, area.X, Math.Max(area.X, area.Right - frameWidth)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - frameHeight)));
    }

    private static int Pixels(double units, double scaling) => (int)Math.Ceiling(units * scaling);
}
