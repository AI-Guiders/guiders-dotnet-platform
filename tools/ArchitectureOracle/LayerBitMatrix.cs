using System.Numerics;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

internal sealed class LayerBitMatrix
{
    public IReadOnlyList<LayerDef> Layers { get; }
    public Dictionary<LayerId, int> IndexById { get; }
    public ulong InternalMask { get; }
    public ulong AssemblyLayerMask { get; }
    public ulong RefLayerMask { get; }
    public ulong[] ForbiddenMask { get; }
    public ulong[] AllowedMask { get; }
    public ulong[] StrictAllowedMask { get; }

    public LayerBitMatrix(ArchitectureSpec spec)
    {
        if (spec.Layers.Count > 64)
            throw new NotSupportedException($"LayerBitMatrix supports up to 64 layers (got {spec.Layers.Count}).");

        Layers = spec.Layers;
        var count = Layers.Count;
        IndexById = new Dictionary<LayerId, int>(count);

        ulong internalMask = 0;
        ulong assemblyMask = 0;
        ulong refMask = 0;

        for (var i = 0; i < count; i++)
        {
            var layer = Layers[i];
            IndexById[layer.Id] = i;
            var bit = 1UL << i;

            if (layer.Kind is LayerKind.Assembly or LayerKind.Namespace)
                internalMask |= bit;
            if (layer.Kind == LayerKind.Assembly)
                assemblyMask |= bit;
            if (layer.Kind is LayerKind.Assembly or LayerKind.External)
                refMask |= bit;
        }

        InternalMask = internalMask;
        AssemblyLayerMask = assemblyMask;
        RefLayerMask = refMask;

        ForbiddenMask = new ulong[count];
        AllowedMask = new ulong[count];
        StrictAllowedMask = new ulong[count];

        foreach (var allow in spec.AllowRules)
        {
            if (IndexById.TryGetValue(allow.From, out var fromIdx)
                && IndexById.TryGetValue(allow.To, out var toIdx))
            {
                AllowedMask[fromIdx] |= 1UL << toIdx;
            }
        }

        foreach (var forbid in spec.ForbidRules)
        {
            if (IndexById.TryGetValue(forbid.From, out var fromIdx)
                && IndexById.TryGetValue(forbid.To, out var toIdx))
            {
                ForbiddenMask[fromIdx] |= 1UL << toIdx;
            }
        }

        if (spec.StrictAllow)
        {
            for (var i = 0; i < count; i++)
            {
                var bit = 1UL << i;
                if ((InternalMask & bit) == 0)
                    continue;
                StrictAllowedMask[i] = InternalMask & ~bit & ~AllowedMask[i];
            }
        }
    }

    public static IEnumerable<int> EnumerateBits(ulong mask)
    {
        while (mask != 0)
        {
            var bitIndex = BitOperations.TrailingZeroCount(mask);
            yield return bitIndex;
            mask &= mask - 1;
        }
    }
}
