// SPDX-License-Identifier: MIT
// Adapted from Zaneris/passenger (https://github.com/Zaneris/passenger)
// Copyright (c) 2026 Ted L

#nullable enable

using AIGuiders.Platform.Execution.Presentation.Binding;
using Xunit;

namespace AIGuiders.Platform.Authoring.Tests;

public sealed class WindowFitTests
{
    private static readonly WindowFit.Box Laptop = new(0, 0, 1920, 1032);
    private const double Scaling = 1.5;
    private static readonly (double Width, double Height) Frame = (16, 40);

    private static readonly (string Name, double Width, double Height, double LeastWidth, double LeastHeight)[] Windows =
    [
        ("Merge", 1300, 800, 800, 400),
        ("New Project", 920, 640, 720, 480),
        ("Attach to Process", 900, 520, 560, 300),
    ];

    [Fact]
    public void Oversized_windows_fit_wholly_on_small_screen_over_owner()
    {
        WindowFit.Box[] owners = [Laptop, new(0, 0, 960, 600), new(960, 432, 960, 600), new(1500, 900, 960, 600), new(-400, -200, 960, 600)];
        foreach ((string name, double width, double height, double leastWidth, double leastHeight) in Windows)
        {
            foreach (WindowFit.Box owner in owners)
            {
                WindowFit.Fitted fit = WindowFit.Within(Laptop, Scaling, (width, height), (leastWidth, leastHeight), Frame, owner);
                WindowFit.Box frame = fit.Frame(Scaling, Frame.Width, Frame.Height);
                Assert.True(
                    frame.X >= Laptop.X && frame.Y >= Laptop.Y && frame.Right <= Laptop.Right && frame.Bottom <= Laptop.Bottom,
                    $"{name} over {owner} opened at {frame}, outside {Laptop}");
                Assert.True(fit.Width >= leastWidth && fit.Height >= leastHeight);
                Assert.True(fit.Width <= width && fit.Height <= height);
            }
        }
    }

    [Fact]
    public void Window_that_fits_keeps_size_and_centres_over_owner()
    {
        WindowFit.Box owner = new(300, 200, 1200, 700);
        WindowFit.Fitted fit = WindowFit.Within(Laptop, Scaling, (520, 360), (420, 280), Frame, owner);
        WindowFit.Box frame = fit.Frame(Scaling, Frame.Width, Frame.Height);
        Assert.Equal((520.0, 360.0), (fit.Width, fit.Height));
        Assert.True(Math.Abs(frame.X + (frame.Width / 2) - (owner.X + (owner.Width / 2))) <= 1);
        Assert.True(Math.Abs(frame.Y + (frame.Height / 2) - (owner.Y + (owner.Height / 2))) <= 1);
    }

    [Fact]
    public void Window_taller_than_screen_keeps_least_with_title_bar_at_top()
    {
        WindowFit.Box area = new(0, 0, 1024, 600);
        WindowFit.Fitted fit = WindowFit.Within(area, 1, (1300, 800), (800, 700), Frame, area);
        Assert.Equal((1008.0, 700.0), (fit.Width, fit.Height));
        Assert.Equal(area.Y, fit.Y);
    }

    [Fact]
    public void Kept_place_clamps_back_onto_negative_coordinate_screen()
    {
        WindowFit.Box left = new(-1920, 0, 1920, 1032);
        WindowFit.Fitted past = WindowFit.Within(left, Scaling, (800, 600), (320, 200), (0, 0), left, (-300, 900));
        WindowFit.Box frame = past.Frame(Scaling, 0, 0);
        Assert.True(frame.Right <= left.Right && frame.Bottom <= left.Bottom && frame.X >= left.X);

        WindowFit.Fitted on = WindowFit.Within(left, Scaling, (800, 600), (320, 200), (0, 0), left, (-1800, 100));
        Assert.Equal((-1800, 100), (on.X, on.Y));
    }
}
