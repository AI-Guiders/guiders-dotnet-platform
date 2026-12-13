using AIGuiders.Platform.IntermediateRepresentation.Presentation;
using AIGuiders.Platform.Notations.Presentation.Topology;
using Xunit;

namespace AIGuiders.Platform.Authoring.Tests;

public sealed class TopologyNotationTests
{
    [Theory]
    [InlineData("(MFD)(F)", TopologyArrangement.MultiHost, 2, "mfd", "forward")]
    [InlineData("(P)(F)(M)", TopologyArrangement.MultiHost, 3, "pfd", "forward")]
    [InlineData("single", TopologyArrangement.SingleSurfaceCompositional, 0, null, null)]
    [InlineData("(F)", TopologyArrangement.SingleSurfaceCompositional, 1, "forward", null)]
    [InlineData("(P+F+M)", TopologyArrangement.SingleSurfaceCompositional, 1, "forward", null)]
    [InlineData("(0.2P + 0.3F + 0.5M)", TopologyArrangement.SingleSurfaceCompositional, 1, "forward", null)]
    [InlineData("(P+M)(F)", TopologyArrangement.MultiHost, 2, "pfd", "forward")]
    [InlineData("(P+F)(M)", TopologyArrangement.MultiHost, 2, "forward", "mfd")]
    public void Parse_assigns_logical_hosts_in_wire_order(
        string wire,
        TopologyArrangement arrangement,
        int hostCount,
        string? firstHostId,
        string? secondHostId)
    {
        var result = TopologyNotation.Parse(wire);
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(arrangement, result.Topology!.Arrangement);
        Assert.Equal(hostCount, result.Topology.HostCount);
        Assert.Equal(wire, result.Topology.SourceWire);

        if (firstHostId is not null)
        {
            Assert.Equal(firstHostId, result.Topology.Hosts[0].HostId);
        }

        if (secondHostId is not null && hostCount > 1)
        {
            Assert.Equal(secondHostId, result.Topology.Hosts[1].HostId);
        }
    }

    [Theory]
    [InlineData("(0.5P+0.5F+0.5M)")]
    [InlineData("(0.25P+F+M)")]
    [InlineData("(1M)")]
    [InlineData("(0.3P/0.7M)(F)")]
    [InlineData("(P/M+F)")]
    public void Parse_rejects_invalid_wires(string wire)
    {
        var result = TopologyNotation.Parse(wire);
        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData("[]", "|", ";", "Pfd", "Lob", "Mfd", "[Pfd;Lob]|[Mfd]", 2, AttentionDisplayRole.Forward, AttentionDisplayRole.Mfd)]
    [InlineData("()", " ", "|", "PFD", "Forward", "MFD", "(PFD|Forward|MFD)", 1, AttentionDisplayRole.Forward, AttentionDisplayRole.Forward)]
    public void Parse_supports_custom_grammar_tokens(
        string brackets,
        string betweenScreens,
        string betweenZones,
        string pfd,
        string forward,
        string mfd,
        string wire,
        int hostCount,
        AttentionDisplayRole firstRole,
        AttentionDisplayRole lastRole)
    {
        var grammar = TopologyGrammar.FromSettings(brackets, betweenScreens, betweenZones, pfd, forward, mfd);
        var result = TopologyNotation.Parse(wire, grammar);
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(hostCount, result.Topology!.HostCount);
        Assert.Equal(firstRole, result.Topology.Hosts[0].Role);
        Assert.Equal(lastRole, result.Topology.Hosts[^1].Role);
    }

    [Fact]
    public void ParseDisplayGroups_preserves_zones_and_weights_without_display_role()
    {
        var result = TopologyNotation.ParseDisplayGroups("(0.25P + 0.75F) (M)");
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, result.Groups.Count);
        Assert.Equal(ZoneComposeKind.Split, result.Groups[0].Compose);
        Assert.Equal(AttentionDisplayRole.Pfd, result.Groups[0].Slots[0].Zone);
        Assert.Equal(0.25, result.Groups[0].Slots[0].Weight);
        Assert.Equal(AttentionDisplayRole.Forward, result.Groups[0].Slots[1].Zone);
        Assert.Equal(0.75, result.Groups[0].Slots[1].Weight);
        Assert.Equal(AttentionDisplayRole.Mfd, result.Groups[1].Slots[0].Zone);
        Assert.Null(result.Groups[1].Slots[0].Weight);
    }

    [Fact]
    public void Parse_one_of_single_top_level()
    {
        var result = TopologyNotation.Parse("(F/P/M)");
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(TopologyArrangement.SingleHostOneOf, result.Topology!.Arrangement);
        var host = Assert.Single(result.Topology.Hosts);
        Assert.Equal(AttentionDisplayRole.PmOneOf, host.Role);
        Assert.Equal(ZoneComposeKind.OneOf, host.Compose);
        Assert.Equal(["f", "p", "m"], host.Zones);
    }

    [Fact]
    public void Host_index_is_wire_order_not_physical_monitor()
    {
        var result = TopologyNotation.Parse("(MFD)(F)");
        Assert.Equal(0, result.Topology!.Hosts[0].HostIndex);
        Assert.Equal(1, result.Topology.Hosts[1].HostIndex);
    }
}
