// SPDX-License-Identifier: MIT
// Screen overlap selection adapted from Zaneris/passenger (https://github.com/Zaneris/passenger)
// Copyright (c) 2026 Ted L (WindowFit / overlap selection)
// Copyright (c) 2026 AI-Guiders (topology screen placement)

#nullable enable

using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AttentionDisplayRole = AIGuiders.Platform.Modeling.Presentation.AttentionDisplayRole;
using PhysicalScreenSelectorKind = AIGuiders.Platform.Modeling.Presentation.PhysicalScreenSelectorKind;

namespace AIGuiders.Platform.Execution.Presentation.Binding;

/// <summary>UI-toolkit-agnostic physical monitor descriptor.</summary>
public readonly record struct DisplayScreenInfo(
    WindowFit.Box WorkingArea,
    double Scaling,
    bool IsPrimary = false,
    string? DeviceName = null);

/// <summary>Placement tuning parameters for multi-host topology resolution.</summary>
public sealed record DisplayPlacementOptions
{
    public double MinForwardWidthDip { get; init; } = 960;

    public double MinPfdWidthDip { get; init; } = 260;

    public double MaxPfdWidthDip { get; init; } = 420;

    public double MinMfdWidthDip { get; init; } = 320;

    public double MaxMfdWidthDip { get; init; } = 520;

    public (double Width, double Height) FrameSizeDip { get; init; } = (0, 0);

    /// <summary>Optional index into the input <c>screens</c> list (or ordered screens) where the Forward host currently stands.</summary>
    public int? PreferredForwardScreenIndex { get; init; }
}

/// <summary>Resolved frame for one logical host in a <see cref="PresentationTopology"/>.</summary>
public readonly record struct DisplayHostFrame(
    int HostIndex,
    AttentionDisplayRole Role,
    int ScreenIndex,
    WindowFit.Fitted Fitted,
    WindowFit.Box WorkingArea,
    double Scaling);

/// <summary>Resolved display bindings and screen frames for all hosts in a topology.</summary>
public sealed record DisplayPlacementPlan(
    IReadOnlyList<DisplayScreenInfo> OrderedScreens,
    DisplayBindingProfile Binding,
    IReadOnlyList<DisplayHostFrame> Frames)
{
    public DisplayHostFrame? TryGetHost(int hostIndex) =>
        Frames.FirstOrDefault(f => f.HostIndex == hostIndex);

    public DisplayHostFrame? TryGetRole(AttentionDisplayRole role) =>
        Frames.FirstOrDefault(f => f.Role == role);
}

/// <summary>
/// Cross-platform monitor selection and topology-to-screen frame resolver combining <see cref="WindowFit"/>
/// with <see cref="PresentationTopology"/> and <see cref="DisplayBindingProfile"/>.
/// </summary>
public static class DisplayPlacementResolver
{
    private static readonly DisplayScreenInfo FallbackScreen =
        new(new WindowFit.Box(0, 0, 1920, 1080), 1.0, IsPrimary: true, DeviceName: null);

    /// <summary>Order monitors deterministically left-to-right, then top-to-bottom.</summary>
    public static IReadOnlyList<DisplayScreenInfo> OrderScreens(IReadOnlyList<DisplayScreenInfo>? screens)
    {
        if (screens is null || screens.Count == 0)
        {
            return [FallbackScreen];
        }

        return [.. screens
            .Select(s => s.Scaling > 0 ? s : s with { Scaling = 1.0 })
            .OrderBy(s => s.WorkingArea.X)
            .ThenBy(s => s.WorkingArea.Y)];
    }

    /// <summary>
    /// Find the index of the screen in <paramref name="screens"/> with the largest pixel-area overlap
    /// against a saved rectangle whose top-left is in pixels and size is in DIPs.
    /// Returns <c>-1</c> if no screen intersects.
    /// </summary>
    public static int FindBestScreenIndexForDipRect(
        int pixelX,
        int pixelY,
        double widthDip,
        double heightDip,
        IReadOnlyList<DisplayScreenInfo> screens)
    {
        int bestIndex = -1;
        long bestArea = 0;
        for (int i = 0; i < screens.Count; i++)
        {
            double scale = screens[i].Scaling > 0 ? screens[i].Scaling : 1.0;
            WindowFit.Box candidate = new(
                pixelX,
                pixelY,
                Math.Max(1, (int)Math.Round(widthDip * scale)),
                Math.Max(1, (int)Math.Round(heightDip * scale)));
            long area = candidate.Intersect(screens[i].WorkingArea).Area;
            if (area > bestArea)
            {
                bestArea = area;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    /// <summary>
    /// Find the index of the screen in <paramref name="screens"/> with the largest pixel-area overlap
    /// against <paramref name="pixelRect"/>, or <c>-1</c> if disjoint from all screens.
    /// </summary>
    public static int FindBestScreenIndex(WindowFit.Box pixelRect, IReadOnlyList<DisplayScreenInfo> screens)
    {
        int bestIndex = -1;
        long bestArea = 0;
        for (int i = 0; i < screens.Count; i++)
        {
            long area = pixelRect.Intersect(screens[i].WorkingArea).Area;
            if (area > bestArea)
            {
                bestArea = area;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    /// <summary>Find the primary screen index (first marked <c>IsPrimary</c>, or 0).</summary>
    public static int FindPrimaryScreenIndex(IReadOnlyList<DisplayScreenInfo> screens)
    {
        for (int i = 0; i < screens.Count; i++)
        {
            if (screens[i].IsPrimary)
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>Build a default <see cref="DisplayBindingProfile"/> for <paramref name="topology"/> over <paramref name="orderedScreens"/>.</summary>
    public static DisplayBindingProfile CreateDefaultBinding(
        PresentationTopology topology,
        IReadOnlyList<DisplayScreenInfo> orderedScreens,
        int? preferredForwardScreenIndex = null)
    {
        ArgumentNullException.ThrowIfNull(topology);
        int count = Math.Max(1, orderedScreens.Count);
        int primaryIdx = FindPrimaryScreenIndex(orderedScreens);
        int forwardScreen = preferredForwardScreenIndex is int pref && pref >= 0 && pref < count
            ? pref
            : count >= 3
                ? (count == 3 ? 1 : primaryIdx)
                : 0;

        List<DisplayHostBinding> bindings = new(topology.Hosts.Count);
        if (topology.Hosts.Count == 3)
        {
            int pfdScreen;
            int mfdScreen;
            if (count >= 3)
            {
                List<int> others = [.. Enumerable.Range(0, count).Where(i => i != forwardScreen)];
                pfdScreen = others[0];
                mfdScreen = others.Count > 1 ? others[1] : others[0];
            }
            else if (count == 2)
            {
                pfdScreen = forwardScreen;
                mfdScreen = forwardScreen == 0 ? 1 : 0;
            }
            else
            {
                pfdScreen = 0;
                forwardScreen = 0;
                mfdScreen = 0;
            }

            foreach (LogicalDisplayHost host in topology.Hosts)
            {
                int target = host.Role switch
                {
                    AttentionDisplayRole.Pfd => pfdScreen,
                    AttentionDisplayRole.Forward => forwardScreen,
                    _ => mfdScreen,
                };
                bindings.Add(new DisplayHostBinding(host.HostIndex, PhysicalScreenSelector.ByIndex(target)));
            }
        }
        else if (topology.Hosts.Count == 2 && preferredForwardScreenIndex is int prefTwo && prefTwo >= 0 && prefTwo < count && count > 1)
        {
            int forwardIdx = -1;
            for (int i = 0; i < topology.Hosts.Count; i++)
            {
                if (topology.Hosts[i].Role == AttentionDisplayRole.Forward)
                {
                    forwardIdx = i;
                    break;
                }
            }

            int otherScreen = Enumerable.Range(0, count).First(i => i != forwardScreen);
            foreach (LogicalDisplayHost host in topology.Hosts)
            {
                int target = host.HostIndex == forwardIdx ? forwardScreen : otherScreen;
                bindings.Add(new DisplayHostBinding(host.HostIndex, PhysicalScreenSelector.ByIndex(target)));
            }
        }
        else if (topology.Hosts.Count == 1 && preferredForwardScreenIndex is int prefOne && prefOne >= 0 && prefOne < count)
        {
            bindings.Add(new DisplayHostBinding(topology.Hosts[0].HostIndex, PhysicalScreenSelector.ByIndex(forwardScreen)));
        }
        else
        {
            foreach (LogicalDisplayHost host in topology.Hosts)
            {
                int target = count > 1
                    ? Math.Min(host.HostIndex, count - 1)
                    : 0;
                bindings.Add(new DisplayHostBinding(host.HostIndex, PhysicalScreenSelector.ByIndex(target)));
            }
        }

        return new DisplayBindingProfile("cascade-cockpit", bindings);
    }

    /// <summary>Resolve physical screen bounds for every logical host in <paramref name="topology"/>.</summary>
    public static DisplayPlacementPlan Resolve(
        PresentationTopology topology,
        IReadOnlyList<DisplayScreenInfo>? screens,
        DisplayBindingProfile? binding = null,
        DisplayPlacementOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(topology);
        DisplayPlacementOptions opts = options ?? new DisplayPlacementOptions();
        IReadOnlyList<DisplayScreenInfo> ordered = OrderScreens(screens);

        int? mappedPreferredForward = null;
        if (opts.PreferredForwardScreenIndex is int inputIdx
            && screens is not null
            && inputIdx >= 0
            && inputIdx < screens.Count)
        {
            DisplayScreenInfo target = screens[inputIdx];
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].WorkingArea == target.WorkingArea
                    && string.Equals(ordered[i].DeviceName, target.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    mappedPreferredForward = i;
                    break;
                }
            }
        }

        DisplayBindingProfile effectiveBinding = binding ?? CreateDefaultBinding(topology, ordered, mappedPreferredForward);
        Dictionary<int, (int ScreenIndex, PhysicalScreenSelector Selector)> assigned = [];

        foreach (LogicalDisplayHost host in topology.Hosts)
        {
            DisplayHostBinding? entry = effectiveBinding.Bindings.FirstOrDefault(b => b.HostIndex == host.HostIndex);
            PhysicalScreenSelector selector = entry?.Screen
                ?? PhysicalScreenSelector.ByIndex(Math.Min(host.HostIndex, ordered.Count - 1));
            int screenIndex = ResolveScreenIndex(selector, ordered);
            assigned[host.HostIndex] = (screenIndex, selector);
        }

        Dictionary<int, DisplayHostFrame> resolved = [];

        foreach (LogicalDisplayHost host in topology.Hosts)
        {
            (int screenIndex, PhysicalScreenSelector selector) = assigned[host.HostIndex];
            if (selector.Kind == PhysicalScreenSelectorKind.UltrawideRegion)
            {
                resolved[host.HostIndex] = BuildRegionFrame(host, screenIndex, ordered[screenIndex], selector, opts.FrameSizeDip);
            }
        }

        IEnumerable<IGrouping<int, LogicalDisplayHost>> byScreen = topology.Hosts
            .Where(h => !resolved.ContainsKey(h.HostIndex))
            .GroupBy(h => assigned[h.HostIndex].ScreenIndex);

        foreach (IGrouping<int, LogicalDisplayHost> group in byScreen)
        {
            DisplayScreenInfo screen = ordered[group.Key];
            List<LogicalDisplayHost> sharing = [.. group.OrderBy(h => h.HostIndex)];
            PlaceOnScreen(group.Key, screen, sharing, opts, resolved);
        }

        List<DisplayHostFrame> orderedFrames =
            [.. topology.Hosts.Select(h => resolved[h.HostIndex])];

        return new DisplayPlacementPlan(ordered, effectiveBinding, orderedFrames);
    }

    private static int ResolveScreenIndex(
        PhysicalScreenSelector selector,
        IReadOnlyList<DisplayScreenInfo> ordered) => selector.Kind switch
    {
        PhysicalScreenSelectorKind.Primary => FindPrimaryScreenIndex(ordered),
        PhysicalScreenSelectorKind.Index when selector.ScreenIndex is int index => Math.Clamp(index, 0, ordered.Count - 1),
        PhysicalScreenSelectorKind.DeviceName when !string.IsNullOrWhiteSpace(selector.DeviceName) =>
            FindDeviceIndex(ordered, selector.DeviceName!),
        _ => FindPrimaryScreenIndex(ordered),
    };

    private static int FindDeviceIndex(IReadOnlyList<DisplayScreenInfo> ordered, string deviceName)
    {
        for (int i = 0; i < ordered.Count; i++)
        {
            if (string.Equals(ordered[i].DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return FindPrimaryScreenIndex(ordered);
    }

    private static void PlaceOnScreen(
        int screenIndex,
        DisplayScreenInfo screen,
        IReadOnlyList<LogicalDisplayHost> hosts,
        DisplayPlacementOptions opts,
        Dictionary<int, DisplayHostFrame> output)
    {
        if (hosts.Count == 1)
        {
            LogicalDisplayHost sole = hosts[0];
            double w = Math.Max(1, Math.Floor((screen.WorkingArea.Width / screen.Scaling) - opts.FrameSizeDip.Width));
            double h = Math.Max(1, Math.Floor((screen.WorkingArea.Height / screen.Scaling) - opts.FrameSizeDip.Height));
            WindowFit.Fitted fitted = WindowFit.Within(
                screen.WorkingArea,
                screen.Scaling,
                (w, h),
                (1, 1),
                opts.FrameSizeDip,
                screen.WorkingArea,
                (screen.WorkingArea.X, screen.WorkingArea.Y));
            output[sole.HostIndex] = new DisplayHostFrame(sole.HostIndex, sole.Role, screenIndex, fitted, screen.WorkingArea, screen.Scaling);
            return;
        }

        double areaWidth = screen.WorkingArea.Width / screen.Scaling;
        if (hosts.Count == 2)
        {
            LogicalDisplayHost? pfd = hosts.FirstOrDefault(h => h.Role == AttentionDisplayRole.Pfd);
            LogicalDisplayHost? forward = hosts.FirstOrDefault(h => h.Role == AttentionDisplayRole.Forward);
            if (pfd is not null && forward is not null)
            {
                double pfdWidth = Math.Clamp(Math.Floor(areaWidth * 0.28), opts.MinPfdWidthDip, opts.MaxPfdWidthDip);
                if (areaWidth >= opts.MinForwardWidthDip + opts.MinPfdWidthDip)
                {
                    output[pfd.HostIndex] = SliceFrame(pfd, screenIndex, screen, 0, pfdWidth, opts.FrameSizeDip);
                    output[forward.HostIndex] = SliceFrame(forward, screenIndex, screen, pfdWidth, areaWidth - pfdWidth, opts.FrameSizeDip);
                }
                else
                {
                    output[pfd.HostIndex] = SliceFrame(pfd, screenIndex, screen, 0, pfdWidth, opts.FrameSizeDip);
                    output[forward.HostIndex] = SliceFrame(forward, screenIndex, screen, 0, areaWidth, opts.FrameSizeDip);
                }

                return;
            }

            double firstWidth = Math.Floor(areaWidth * 0.45);
            output[hosts[0].HostIndex] = SliceFrame(hosts[0], screenIndex, screen, 0, firstWidth, opts.FrameSizeDip);
            output[hosts[1].HostIndex] = SliceFrame(hosts[1], screenIndex, screen, firstWidth, areaWidth - firstWidth, opts.FrameSizeDip);
            return;
        }

        double pWidth = Math.Clamp(Math.Floor(areaWidth * 0.22), opts.MinPfdWidthDip, opts.MaxPfdWidthDip);
        double mWidth = Math.Clamp(Math.Floor(areaWidth * 0.28), opts.MinMfdWidthDip, opts.MaxMfdWidthDip);
        double fWidth = Math.Max(Math.Min(opts.MinForwardWidthDip, areaWidth), areaWidth - pWidth - mWidth);
        double fX = Math.Max(0, Math.Min(pWidth, areaWidth - fWidth));
        double mX = Math.Max(0, areaWidth - mWidth);

        foreach (LogicalDisplayHost host in hosts)
        {
            output[host.HostIndex] = host.Role switch
            {
                AttentionDisplayRole.Pfd => SliceFrame(host, screenIndex, screen, 0, pWidth, opts.FrameSizeDip),
                AttentionDisplayRole.Forward => SliceFrame(host, screenIndex, screen, fX, fWidth, opts.FrameSizeDip),
                _ => SliceFrame(host, screenIndex, screen, mX, mWidth, opts.FrameSizeDip),
            };
        }
    }

    private static DisplayHostFrame SliceFrame(
        LogicalDisplayHost host,
        int screenIndex,
        DisplayScreenInfo screen,
        double xOffsetDip,
        double widthDip,
        (double Width, double Height) frameSizeDip)
    {
        double areaHeightDip = screen.WorkingArea.Height / screen.Scaling;
        double wantedW = Math.Max(1, widthDip - frameSizeDip.Width);
        double wantedH = Math.Max(1, areaHeightDip - frameSizeDip.Height);
        int xPx = screen.WorkingArea.X + (int)Math.Round(xOffsetDip * screen.Scaling);
        WindowFit.Fitted fitted = WindowFit.Within(
            screen.WorkingArea,
            screen.Scaling,
            (wantedW, wantedH),
            (1, 1),
            frameSizeDip,
            screen.WorkingArea,
            (xPx, screen.WorkingArea.Y));
        return new DisplayHostFrame(host.HostIndex, host.Role, screenIndex, fitted, screen.WorkingArea, screen.Scaling);
    }

    private static DisplayHostFrame BuildRegionFrame(
        LogicalDisplayHost host,
        int screenIndex,
        DisplayScreenInfo screen,
        PhysicalScreenSelector selector,
        (double Width, double Height) frameSizeDip)
    {
        double areaWidth = screen.WorkingArea.Width / screen.Scaling;
        double areaHeight = screen.WorkingArea.Height / screen.Scaling;
        double left = Math.Clamp(selector.RegionLeft ?? 0, 0, 1) * areaWidth;
        double top = Math.Clamp(selector.RegionTop ?? 0, 0, 1) * areaHeight;
        double width = Math.Max(1, (Math.Clamp(selector.RegionWidth ?? 1, 0.1, 1) * areaWidth) - frameSizeDip.Width);
        double height = Math.Max(1, (Math.Clamp(selector.RegionHeight ?? 1, 0.1, 1) * areaHeight) - frameSizeDip.Height);
        int xPx = screen.WorkingArea.X + (int)Math.Round(left * screen.Scaling);
        int yPx = screen.WorkingArea.Y + (int)Math.Round(top * screen.Scaling);
        WindowFit.Fitted fitted = WindowFit.Within(
            screen.WorkingArea,
            screen.Scaling,
            (width, height),
            (1, 1),
            frameSizeDip,
            screen.WorkingArea,
            (xPx, yPx));
        return new DisplayHostFrame(host.HostIndex, host.Role, screenIndex, fitted, screen.WorkingArea, screen.Scaling);
    }
}
