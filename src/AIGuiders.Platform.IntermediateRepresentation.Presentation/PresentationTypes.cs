#nullable enable

using System.Linq;
using PresentationModel = AIGuiders.Platform.Modeling.Presentation;

namespace AIGuiders.Platform.IntermediateRepresentation.Presentation;

/// <summary>Logical host / scan slot from topology wire — ordered, not tied to OS monitor index.</summary>
public sealed record LogicalDisplayHost(
    int HostIndex,
    string HostId,
    AttentionDisplayRole Role,
    ZoneComposeKind Compose,
    IReadOnlyList<string> ChannelStack,
    string ActiveChannel)
{
    public PresentationModel.LogicalDisplayHost ToModel() => new(
        HostIndex,
        HostId,
        Role,
        Compose,
        FSharpInterop.ToFSharpList(ChannelStack),
        ActiveChannel);

    public static LogicalDisplayHost FromModel(PresentationModel.LogicalDisplayHost model) => new(
        model.HostIndex,
        model.HostId,
        model.Role,
        model.Compose,
        FSharpInterop.FromList(model.ChannelStack),
        model.ActiveChannel);
}

/// <summary>Semantic topology from <c>.deck</c> — CDS and surfaces consume this, not raw strings.</summary>
public sealed record PresentationTopology(
    TopologyArrangement Arrangement,
    IReadOnlyList<LogicalDisplayHost> Hosts,
    string SourceWire)
{
    public int HostCount => ToModel().HostCount;

    public PresentationModel.PresentationTopology ToModel() => new(
        Arrangement,
        FSharpInterop.ToFSharpList(Hosts.Select(static host => host.ToModel())),
        SourceWire);

    public static PresentationTopology FromModel(PresentationModel.PresentationTopology model) => new(
        model.Arrangement,
        FSharpInterop.FromList(model.Hosts).Select(LogicalDisplayHost.FromModel).ToArray(),
        model.SourceWire);
}

public sealed partial record PhysicalScreenSelector(
    PhysicalScreenSelectorKind Kind,
    int? ScreenIndex = null,
    string? DeviceName = null,
    double? RegionLeft = null,
    double? RegionTop = null,
    double? RegionWidth = null,
    double? RegionHeight = null)
{
    public static PhysicalScreenSelector Primary() =>
        new(PhysicalScreenSelectorKind.Primary);

    public static PhysicalScreenSelector ByIndex(int index) =>
        new(PhysicalScreenSelectorKind.Index, ScreenIndex: index);

    public static PhysicalScreenSelector ByDeviceName(string deviceName) =>
        new(PhysicalScreenSelectorKind.DeviceName, DeviceName: deviceName);

    public static PhysicalScreenSelector UltrawideRegion(double left, double top, double width, double height) =>
        new(
            PhysicalScreenSelectorKind.UltrawideRegion,
            RegionLeft: left,
            RegionTop: top,
            RegionWidth: width,
            RegionHeight: height);

    public PresentationModel.PhysicalScreenSelector ToModel() => new(
        Kind,
        FSharpInterop.OptInt(ScreenIndex),
        FSharpInterop.OptString(DeviceName),
        FSharpInterop.OptDouble(RegionLeft),
        FSharpInterop.OptDouble(RegionTop),
        FSharpInterop.OptDouble(RegionWidth),
        FSharpInterop.OptDouble(RegionHeight));

    public static PhysicalScreenSelector FromModel(PresentationModel.PhysicalScreenSelector model) => new(
        model.Kind,
        FSharpInterop.OptInt(model.ScreenIndex),
        FSharpInterop.OptString(model.DeviceName),
        FSharpInterop.OptDouble(model.RegionLeft),
        FSharpInterop.OptDouble(model.RegionTop),
        FSharpInterop.OptDouble(model.RegionWidth),
        FSharpInterop.OptDouble(model.RegionHeight));
}

/// <summary>Runtime binding: logical <see cref="LogicalDisplayHost.HostIndex"/> → physical screen.</summary>
public sealed record DisplayHostBinding(int HostIndex, PhysicalScreenSelector Screen)
{
    public PresentationModel.DisplayHostBinding ToModel() => new(
        HostIndex,
        Screen.ToModel());

    public static DisplayHostBinding FromModel(PresentationModel.DisplayHostBinding model) => new(
        model.HostIndex,
        PhysicalScreenSelector.FromModel(model.Screen));
}

/// <summary>Operator / machine display layout — separate from <see cref="PresentationTopology"/>.</summary>
public sealed record DisplayBindingProfile(
    string ProfileId,
    IReadOnlyList<DisplayHostBinding> Bindings)
{
    public PresentationModel.DisplayBindingProfile ToModel() => new(
        ProfileId,
        Bindings.Select(static binding => binding.ToModel()).ToArray());

    public static DisplayBindingProfile FromModel(PresentationModel.DisplayBindingProfile model) => new(
        model.ProfileId,
        model.Bindings.Select(DisplayHostBinding.FromModel).ToArray());
}
