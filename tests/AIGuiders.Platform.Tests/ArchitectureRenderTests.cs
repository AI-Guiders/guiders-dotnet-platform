using AIGuiders.Platform.Execution.Architecture;
using AIGuiders.Platform.Execution.Architecture.Render;
using Xunit;

namespace AIGuiders.Platform.Tests;

public sealed class ArchitectureRenderTests(ArchitectureOracleFixture fixture)
    : IClassFixture<ArchitectureOracleFixture>
{
    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    [InlineData(6, 3)]
    public void Architecture_beta_renderer_chains_junction_buses_without_port_collisions(
        int incomingCount,
        int expectedJunctions)
    {
        var nodes = new List<SceneNode>();
        var edges = new List<SceneEdge>();
        var hub = new LayerId("hub");

        for (var i = 1; i <= incomingCount; i++)
        {
            var lid = new LayerId($"n{i}");
            nodes.Add(new SceneNode(lid, LayerKind.Assembly, SceneGroup.Platform));
            edges.Add(new SceneEdge(lid, hub, ActualEdgeStatus.Denied, [$"N{i}"]));
        }
        nodes.Add(new SceneNode(hub, LayerKind.Api, SceneGroup.Boundaries));

        var scene = new ArchitectureScene("bus_test", IsActual: true, DarkCockpit: true, nodes, edges);
        var busGraph = MermaidArchitectureBetaRenderer.BuildBusGraph(scene);

        Assert.Equal(expectedJunctions, busGraph.Nodes.Count(n => n.Kind == BusNodeKind.Junction));

        var usedInputs = new HashSet<(string ToId, BusPort ToPort)>();
        foreach (var e in busGraph.Edges)
            Assert.True(usedInputs.Add((e.ToId, e.ToPort)), $"Port collision at {e.ToId}:{e.ToPort}");

        var abeta = fixture.RenderPipeline.Render(scene, RenderFormat.ArchitectureBeta).Text;
        Assert.Contains("junction bus_hub_0", abeta);
    }
}
