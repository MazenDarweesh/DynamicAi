using System.Text.Json;
using DynamicAi.Api.Extensions;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace DynamicAI.Tests.Unit.Api;

public class ProductionConfigurationTests
{
    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DynamicAi.sln")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("test execution directory should live inside the repository");
        return dir!.FullName;
    }

    [Fact]
    public void AppSettings_ShouldNotContainHardcodedAppDbConnectionString()
    {
        var path = Path.Combine(ResolveRepoRoot(), "src", "DynamicAi.Api", "appsettings.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));

        var appDbConn = doc.RootElement
            .GetProperty("ConnectionStrings")
            .GetProperty("AppDbContextConnection")
            .GetString();

        appDbConn.Should().BeNullOrEmpty("production appsettings.json must not store database passwords");
    }

    [Fact]
    public void AppSettings_ShouldHaveSafeProductionHostingDefaults()
    {
        var path = Path.Combine(ResolveRepoRoot(), "src", "DynamicAi.Api", "appsettings.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var hosting = doc.RootElement.GetProperty("Hosting");

        hosting.GetProperty("PathBase").GetString().Should().BeEmpty();
        hosting.GetProperty("EnableHttpsRedirection").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void AddDynamicAiServices_WithConfiguredCorsOrigins_ShouldRegisterCustomOrigins()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cors:AllowedOrigins:0"] = "https://erp.company.com",
                ["Cors:AllowedOrigins:1"] = "https://ai-admin.company.com"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddDynamicAiServices(config);

        using var provider = services.BuildServiceProvider();
        var corsOptions = provider.GetRequiredService<IOptions<CorsOptions>>().Value;
        var policy = corsOptions.GetPolicy(ServiceCollectionExtensions.CorsPolicyName);

        policy.Should().NotBeNull();
        policy!.Origins.Should().BeEquivalentTo("https://erp.company.com", "https://ai-admin.company.com");
    }

    [Fact]
    public void AddDynamicAiServices_WithoutConfiguredCorsOrigins_ShouldFallbackToLocalhostDefaults()
    {
        var config = new ConfigurationBuilder().Build();

        var services = new ServiceCollection();
        services.AddDynamicAiServices(config);

        using var provider = services.BuildServiceProvider();
        var corsOptions = provider.GetRequiredService<IOptions<CorsOptions>>().Value;
        var policy = corsOptions.GetPolicy(ServiceCollectionExtensions.CorsPolicyName);

        policy.Should().NotBeNull();
        policy!.Origins.Should().BeEquivalentTo("http://localhost:4200", "http://localhost:8080");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddDynamicAiServices_TrustForwardedHeaders_ShouldConfigureKnownProxiesSafely(bool trustForwardedHeaders)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Hosting:TrustForwardedHeaders"] = trustForwardedHeaders.ToString()
            })
            .Build();

        var services = new ServiceCollection();
        services.AddDynamicAiServices(config);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        options.ForwardedHeaders.Should().Be(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
        if (trustForwardedHeaders)
        {
            options.KnownNetworks.Should().BeEmpty();
            options.KnownProxies.Should().BeEmpty();
        }
        else
        {
            options.KnownProxies.Should().NotBeEmpty();
        }
    }
}
