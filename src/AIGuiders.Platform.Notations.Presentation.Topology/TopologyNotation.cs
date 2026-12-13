using Microsoft.FSharp.Core;
using PresentationModel = AIGuiders.Platform.Modeling.Presentation;

namespace AIGuiders.Platform.Notations.Presentation.Topology;

/// <summary>Grammar tokens for presentation topology wires (from <c>[display.screens.grammar]</c>).</summary>
public sealed record TopologyGrammar(
    char ScreenOpen = '(',
    char ScreenClose = ')',
    string ScreenSeparator = " ",
    string ZoneSeparator = "+",
    string PfdZoneIdentifier = "P",
    string ForwardZoneIdentifier = "F",
    string MfdZoneIdentifier = "M")
{
    public static TopologyGrammar Default { get; } = new();

    public static TopologyGrammar FromSettings(
        string? brackets,
        string? betweenScreens,
        string? betweenZones,
        string? pfdZoneIdentifier = null,
        string? forwardZoneIdentifier = null,
        string? mfdZoneIdentifier = null)
    {
        PresentationModel.TopologyGrammar m = PresentationModel.TopologyGrammar.FromSettings(
            brackets,
            betweenScreens,
            betweenZones,
            pfdZoneIdentifier,
            forwardZoneIdentifier,
            mfdZoneIdentifier);
        return new(
            m.ScreenOpen,
            m.ScreenClose,
            m.ScreenSeparator,
            m.ZoneSeparator,
            m.PfdZoneIdentifier,
            m.ForwardZoneIdentifier,
            m.MfdZoneIdentifier);
    }

    internal PresentationModel.TopologyGrammar ToModel() =>
        new(
            ScreenOpen,
            ScreenClose,
            ScreenSeparator,
            ZoneSeparator,
            PfdZoneIdentifier,
            ForwardZoneIdentifier,
            MfdZoneIdentifier);
}

/// <summary>One attention zone placed on a display group with optional split weight.</summary>
public readonly record struct PresentationZoneSlot(
    AttentionDisplayRole Zone,
    double? Weight,
    string Token);

/// <summary>Parsed display group (neutral display + placed zones, no role on the display itself).</summary>
public sealed record PresentationDisplayGroup(
    ZoneComposeKind Compose,
    IReadOnlyList<PresentationZoneSlot> Slots);

public sealed record DisplayGroupsParseResult(
    IReadOnlyList<PresentationDisplayGroup> Groups,
    string? Error)
{
    public bool IsSuccess => Error is null;

    public static DisplayGroupsParseResult Ok(IReadOnlyList<PresentationDisplayGroup> groups) => new(groups, null);

    public static DisplayGroupsParseResult Fail(string error) => new([], error);
}

/// <summary>
/// Parse topology wires e.g. <c>(F)</c>, <c>(P+F+M)</c>, <c>(P+M)(F)</c>, <c>(P)(F)(M)</c>, <c>(F/P/M)</c>, <c>single</c> → <see cref="PresentationTopology"/>.
/// Delegates to pure F# algebra in <see cref="PresentationModel.TopologyNotation"/>.
/// </summary>
public static class TopologyNotation
{
    public static DisplayGroupsParseResult ParseDisplayGroups(string? wire) =>
        ParseDisplayGroups(wire, TopologyGrammar.Default);

    public static DisplayGroupsParseResult ParseDisplayGroups(string? wire, TopologyGrammar? grammar)
    {
        PresentationModel.TopologyGrammar effectiveGrammar = (grammar ?? TopologyGrammar.Default).ToModel();
        var result = PresentationModel.TopologyNotation.parseDisplayGroupsWithGrammar(effectiveGrammar, wire ?? string.Empty);
        if (result.IsError)
        {
            return DisplayGroupsParseResult.Fail(result.ErrorValue);
        }

        List<PresentationDisplayGroup> groups = [];
        foreach (PresentationModel.PresentationDisplayGroup grp in result.ResultValue)
        {
            List<PresentationZoneSlot> slots = [];
            foreach (PresentationModel.PresentationZoneSlot slot in grp.Slots)
            {
                double? w = slot.Weight is not null && FSharpOption<double>.get_IsSome(slot.Weight)
                    ? slot.Weight.Value
                    : null;
                slots.Add(new PresentationZoneSlot(slot.Zone, w, slot.Token));
            }

            groups.Add(new PresentationDisplayGroup(grp.Compose, slots));
        }

        return DisplayGroupsParseResult.Ok(groups);
    }

    public static TopologyParseResult Parse(string? wire) =>
        Parse(wire, TopologyGrammar.Default);

    public static TopologyParseResult Parse(string? wire, TopologyGrammar? grammar)
    {
        PresentationModel.TopologyGrammar effectiveGrammar = (grammar ?? TopologyGrammar.Default).ToModel();
        PresentationModel.TopologyParseResult result =
            PresentationModel.TopologyNotation.parseWithGrammar(effectiveGrammar, wire ?? string.Empty);

        if (result.IsSuccess
            && result.Topology is not null
            && FSharpOption<PresentationModel.PresentationTopology>.get_IsSome(result.Topology))
        {
            return TopologyParseResult.Ok(PresentationTopology.FromModel(result.Topology.Value));
        }

        string err = result.Error is not null && FSharpOption<string>.get_IsSome(result.Error)
            ? result.Error.Value
            : "Topology parse failed.";
        return TopologyParseResult.Fail(err);
    }
}
