using AIGuiders.Platform.Execution.Architecture;
using AIGuiders.Platform.Execution.Architecture.Engines.ArchUnitNet;
using AIGuiders.Platform.Execution.Architecture.Engines.Roslyn;
using AIGuiders.Platform.Execution.Architecture.Render;
using AIGuiders.Platform.Modeling.Language.Parse.Core;
using AIGuiders.Platform.Tools.ArchitectureOracle.DataAcquisition;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AIGuiders.Platform.Tools.ArchitectureOracle;

public static class ArchitectureOracleServiceCollectionExtensions
{
    public static IServiceCollection AddArchitectureOracle(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ILanguageWorkspaceSource, DiskLanguageWorkspaceSource>();
        services.TryAddSingleton<IArchitectureSpecCompiler>(sp =>
            new ArchitectureSpecCompiler(sp.GetRequiredService<ILanguageWorkspaceSource>()));

        services.AddSingleton<IArchitectureEngine, ArchUnitNetEngine>();
        services.AddSingleton<IArchitectureEngine, RoslynEngine>();
        services.TryAddSingleton<IAssemblyDiscovery, AssemblyDiscovery>();
        services.TryAddSingleton<IArchitectureKernel, ArchitectureKernel>();

        services.AddSingleton<IArchitectureSceneRenderer, MermaidElkRenderer>();
        services.AddSingleton<IArchitectureSceneRenderer, MermaidArchitectureBetaRenderer>();
        services.TryAddSingleton<IArchitectureRenderPipeline, ArchitectureRenderPipeline>();

        services.TryAddSingleton<IAspecReversePlanner, AspecReversePlanner>();
        services.TryAddSingleton<IAspecScaffoldPlanner, AspecScaffoldPlanner>();
        services.TryAddSingleton<IScaffoldExecutor, DotNetScaffoldDal>();
        services.TryAddSingleton<ISolutionTopologySource, DotNetSlnxTopologySource>();

        services.TryAddSingleton<ArchitectureOracleApp>();
        return services;
    }
}
