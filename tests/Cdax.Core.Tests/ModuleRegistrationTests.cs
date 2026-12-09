using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Cdax.Core.Tests;

public sealed class ModuleRegistrationTests
{
    private sealed record Started(string Id);

    private sealed class FakeModule(ComponentManifest manifest) : ICdaxModule
    {
        public ComponentManifest Manifest { get; } = manifest;

        public void AddServices(IServiceCollection services, IConfiguration configuration) =>
            services.AddSingleton(new Started(Manifest.Id));
    }

    private static ComponentManifest M(string id, string[]? dependsOn = null, bool enabled = true) =>
        new(id, "1.0.0", ComponentKind.Feature, dependsOn ?? [], [], null, enabled);

    private static DictionaryConfiguration Config(params (string Key, string Value)[] settings) =>
        new DictionaryConfiguration(settings.ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal));

    /// <summary>A flat in-memory configuration, enough for the enablement keys under test.</summary>
    private sealed class DictionaryConfiguration(Dictionary<string, string> values) : IConfiguration
    {
        public string? this[string key]
        {
            get => values.TryGetValue(key, out var value) ? value : null;
            set => values[key] = value!;
        }

        public IEnumerable<IConfigurationSection> GetChildren() => [];

        public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);

        public IConfigurationSection GetSection(string key) => throw new NotSupportedException();
    }

    private static List<string> Start(
        IEnumerable<ICdaxModule> modules, IConfiguration configuration, CdaxModuleOptions? options = null)
    {
        var services = new ServiceCollection();
        services.AddCdaxModules(configuration, modules, options);
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<Started>().Select(s => s.Id).ToList();
    }

    [Fact]
    public void Modules_are_enabled_when_no_setting_exists()
    {
        var started = Start([new FakeModule(M("a"))], Config());

        Assert.Equal(["a"], started);
    }

    [Fact]
    public void An_explicit_false_setting_disables_a_module()
    {
        var started = Start([new FakeModule(M("a"))], Config(("Cdax:Modules:a:Enabled", "false")));

        Assert.Empty(started);
    }

    [Fact]
    public void A_manifest_default_of_false_applies_only_without_a_setting()
    {
        var optional = new FakeModule(M("opt") with { EnabledByDefault = false });

        Assert.Empty(Start([optional], Config()));
        Assert.Equal(["opt"], Start([optional], Config(("Cdax:Modules:opt:Enabled", "true"))));
    }

    [Fact]
    public void Enabled_modules_register_in_dependency_order()
    {
        var started = Start(
            [new FakeModule(M("b", ["a"])), new FakeModule(M("a"))],
            Config());

        Assert.Equal(["a", "b"], started);
    }

    [Fact]
    public void An_enabled_module_with_a_disabled_dependency_fails_the_start()
    {
        var modules = new ICdaxModule[] { new FakeModule(M("a", ["b"])), new FakeModule(M("b")) };

        var error = Assert.Throws<ComponentGraphException>(() =>
            Start(modules, Config(("Cdax:Modules:b:Enabled", "false"))));

        Assert.Contains("'a' needs disabled component(s): b", error.Message);
    }

    [Fact]
    public void Legacy_key_prefixes_are_read_only_when_the_new_key_is_absent()
    {
        var options = new CdaxModuleOptions { LegacyKeyPrefixes = ["Old:Components:"] };
        var modules = new ICdaxModule[] { new FakeModule(M("a")) };

        Assert.Empty(Start(modules, Config(("Old:Components:a:Enabled", "false")), options));
        Assert.Equal(["a"], Start(modules, Config(("Old:Components:a:Enabled", "false"), ("Cdax:Modules:a:Enabled", "true")), options));
    }

    [Fact]
    public void Legacy_ids_read_the_setting_of_the_id_they_had()
    {
        var options = new CdaxModuleOptions
        {
            LegacyIds = new Dictionary<string, string>(StringComparer.Ordinal) { ["ryusei"] = "ryusei-schedule" },
        };
        var modules = new ICdaxModule[] { new FakeModule(M("ryusei")) };

        Assert.Empty(Start(modules, Config(("Cdax:Modules:ryusei-schedule:Enabled", "false")), options));
        Assert.Equal(["ryusei"], Start(modules, Config(), options));
    }

    [Fact]
    public void The_default_options_read_no_legacy_key()
    {
        var modules = new ICdaxModule[] { new FakeModule(M("a")) };

        Assert.Equal(["a"], Start(modules, Config(("Old:Components:a:Enabled", "false"))));
    }

    private sealed class HalfRegisteringModule(ComponentManifest manifest) : ICdaxModule
    {
        public ComponentManifest Manifest { get; } = manifest;

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton(new Started(Manifest.Id));
            throw new FormatException("boom");
        }
    }

    [Fact]
    public void A_module_that_throws_leaves_the_collection_as_it_was_and_keeps_its_exception_type()
    {
        var services = new ServiceCollection();
        services.AddSingleton("before");

        var error = Assert.Throws<FormatException>(() => services.AddCdaxModules(
            Config(), [new FakeModule(M("a")), new HalfRegisteringModule(M("b", ["a"]))]));

        Assert.Equal("b", error.Data[CdaxModuleRegistration.FailedComponentIdKey]);
        var remaining = Assert.Single(services);
        Assert.Equal(typeof(string), remaining.ServiceType);
    }
}
