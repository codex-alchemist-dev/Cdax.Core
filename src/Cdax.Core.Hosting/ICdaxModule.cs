using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Cdax.Core.Hosting;

/// <summary>
/// The entry point of a module. The host calls <see cref="AddServices"/> in dependency order, and only for enabled
/// modules. A module registers its own services and nothing else.
/// </summary>
public interface ICdaxModule
{
    ComponentManifest Manifest { get; }

    void AddServices(IServiceCollection services, IConfiguration configuration);
}
