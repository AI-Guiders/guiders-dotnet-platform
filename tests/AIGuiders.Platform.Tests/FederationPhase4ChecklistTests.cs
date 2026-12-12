#nullable enable

using Xunit;

namespace AIGuiders.Platform.Tests;

/// <summary>GUIDERS-ADR-0066 Phase 4 — platform docs and living matrix checks (planet checks belong in planet repos).</summary>
public sealed class FederationPhase4ChecklistTests
{
    [Fact]
    public void Adr_0066_phase_4_is_shipped()
    {
        var adr = FindRepoFile("docs", "adr", "GUIDERS-ADR-0066-code-center-federation-product.md");
        var text = File.ReadAllText(adr);
        Assert.Contains("ship-avalonedit-phase4", text);
        Assert.Contains("| **4** | Submodule mirror-fork", text);
        Assert.DoesNotContain("| **4** | Submodule mirror-fork + deprecate NuGet/direct AvalonEdit refs in federation samples | Planned", text);
    }

    [Fact]
    public void Living_matrix_records_ship_avalonedit_phase4()
    {
        var matrix = File.ReadAllText(FindGuidersFsharpFile("docs", "federation", "model-extraction-living-matrix.md"));
        Assert.Contains("ship-avalonedit-phase4", matrix);
        Assert.Contains("**shipped**", matrix);
    }

    static string FindRepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new InvalidOperationException($"Could not locate {string.Join('/', parts)}.");
    }

    static string FindGuidersFsharpFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var sibling = Path.Combine([dir.FullName, "guiders-fsharp", .. parts]);
            if (File.Exists(sibling))
                return sibling;
        }

        throw new InvalidOperationException($"Could not locate guiders-fsharp/{string.Join('/', parts)}.");
    }
}
