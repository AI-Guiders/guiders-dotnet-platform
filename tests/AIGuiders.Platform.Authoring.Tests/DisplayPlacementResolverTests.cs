#nullable enable

using AIGuiders.Platform.Execution.Presentation.Binding;
using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Xunit;

namespace AIGuiders.Platform.Authoring.Tests;

public sealed class DisplayPlacementResolverTests
{
    private static PresentationTopology Cockpit()
    {
        TopologyParseResult parsed = TopologyNotation.Parse("(P)(F)(M)");
        Assert.True(parsed.IsSuccess, parsed.Error);
        return parsed.Topology!;
    }

    [Fact]
    public void Resolve_partitions_1_2_and_3_screens_and_keeps_frames_within_working_areas()
    {
        PresentationTopology topology = Cockpit();

        DisplayPlacementPlan one = DisplayPlacementResolver.Resolve(
            topology,
            [new DisplayScreenInfo(new WindowFit.Box(0, 0, 1920, 1080), 1.0, IsPrimary: true)]);
        Assert.Equal(3, one.Frames.Count);
        Assert.True(one.Frames[0].Fitted.X < one.Frames[1].Fitted.X && one.Frames[1].Fitted.X < one.Frames[2].Fitted.X);

        DisplayPlacementPlan two = DisplayPlacementResolver.Resolve(
            topology,
            [
                new DisplayScreenInfo(new WindowFit.Box(0, 0, 1920, 1080), 1.0, IsPrimary: true),
                new DisplayScreenInfo(new WindowFit.Box(1920, 0, 1920, 1080), 1.0),
            ]);
        Assert.Equal(0, two.TryGetRole(AttentionDisplayRole.Pfd)!.Value.ScreenIndex);
        Assert.Equal(0, two.TryGetRole(AttentionDisplayRole.Forward)!.Value.ScreenIndex);
        Assert.Equal(1, two.TryGetRole(AttentionDisplayRole.Mfd)!.Value.ScreenIndex);

        DisplayPlacementPlan three = DisplayPlacementResolver.Resolve(
            topology,
            [
                new DisplayScreenInfo(new WindowFit.Box(0, 0, 1920, 1080), 1.0),
                new DisplayScreenInfo(new WindowFit.Box(1920, 0, 2560, 1440), 1.0, IsPrimary: true),
                new DisplayScreenInfo(new WindowFit.Box(4480, 0, 1920, 1080), 1.0),
            ]);
        Assert.Equal(0, three.TryGetRole(AttentionDisplayRole.Pfd)!.Value.Fitted.X);
        Assert.Equal(1920, three.TryGetRole(AttentionDisplayRole.Forward)!.Value.Fitted.X);
        Assert.Equal(4480, three.TryGetRole(AttentionDisplayRole.Mfd)!.Value.Fitted.X);
    }

    [Fact]
    public void Resolve_respects_preferred_forward_screen_and_json_profile_overrides()
    {
        PresentationTopology topology = Cockpit();
        DisplayScreenInfo[] screens =
        [
            new(new WindowFit.Box(0, 0, 1920, 1080), 1.0),
            new(new WindowFit.Box(1920, 0, 1920, 1080), 1.0, IsPrimary: true),
        ];

        DisplayPlacementPlan keptForward = DisplayPlacementResolver.Resolve(
            topology,
            screens,
            options: new DisplayPlacementOptions { PreferredForwardScreenIndex = 1 });
        Assert.Equal(1, keptForward.TryGetRole(AttentionDisplayRole.Forward)!.Value.ScreenIndex);
        Assert.Equal(1, keptForward.TryGetRole(AttentionDisplayRole.Pfd)!.Value.ScreenIndex);
        Assert.Equal(0, keptForward.TryGetRole(AttentionDisplayRole.Mfd)!.Value.ScreenIndex);

        const string json = """
            {
              "profileId": "custom",
              "bindings": [
                { "hostIndex": 0, "screen": "device:HDMI-2" },
                { "hostIndex": 1, "screen": "ultrawide:0.25,0,0.5,1" },
                { "hostIndex": 2, "screen": "primary" }
              ]
            }
            """;
        DisplayBindingProfile profile = DisplayBindingSources.ProfileFromJson(json, "test").Load();
        DisplayScreenInfo[] named =
        [
            new(new WindowFit.Box(0, 0, 3840, 1080), 1.0, IsPrimary: true, DeviceName: "DP-1"),
            new(new WindowFit.Box(3840, 0, 1920, 1080), 1.0, IsPrimary: false, DeviceName: "HDMI-2"),
        ];
        DisplayPlacementPlan custom = DisplayPlacementResolver.Resolve(topology, named, profile);
        Assert.Equal(3840, custom.TryGetRole(AttentionDisplayRole.Pfd)!.Value.Fitted.X);
        Assert.Equal(960, custom.TryGetRole(AttentionDisplayRole.Forward)!.Value.Fitted.X);
        Assert.Equal(1920, custom.TryGetRole(AttentionDisplayRole.Forward)!.Value.Fitted.Width);
        Assert.Equal(0, custom.TryGetRole(AttentionDisplayRole.Mfd)!.Value.Fitted.X);
    }

    [Fact]
    public void FindBestScreenIndexForDipRect_picks_screen_with_largest_overlap_or_minus_one()
    {
        DisplayScreenInfo[] screens =
        [
            new(new WindowFit.Box(0, 0, 1920, 1080), 1.0, IsPrimary: true),
            new(new WindowFit.Box(1920, 0, 1920, 1080), 1.5),
        ];

        // Straddling screen boundary, majority on screen 1 (scaled 1.5 -> 1200px wide starting at 1800 -> 1080px on screen 1).
        int best = DisplayPlacementResolver.FindBestScreenIndexForDipRect(1800, 100, 800, 600, screens);
        Assert.Equal(1, best);

        // Disjoint (disconnected monitor).
        int missing = DisplayPlacementResolver.FindBestScreenIndexForDipRect(5000, 0, 800, 600, screens);
        Assert.Equal(-1, missing);
    }
}
