using Factory.Line.Agents;
using Factory.Line.Ai;
using Factory.Line.Records;
using Factory.Line.Verifier;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Line;

/// <summary>
/// Registers the line with a host's dependency injection container.
/// </summary>
/// <remarks>
/// A C# 14 extension block: <c>AddFactoryLine</c> reads like a method of <see cref="IServiceCollection"/>, the way
/// ASP.NET Core's own <c>AddRazorComponents</c> does.
/// </remarks>
public static class LineServices
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Adds everything a host needs to run work orders through the line.
        /// </summary>
        public IServiceCollection AddFactoryLine(FactoryOptions options) => services
            .AddSingleton(options)
            .AddSingleton<RunStore>()
            .AddSingleton<ReleaseCatalog>()
            .AddSingleton<ChatClientFactory>()
            .AddSingleton<StationAgents>()
            .AddSingleton<VerifierClient>()
            .AddSingleton<LineRunner>();
    }
}
