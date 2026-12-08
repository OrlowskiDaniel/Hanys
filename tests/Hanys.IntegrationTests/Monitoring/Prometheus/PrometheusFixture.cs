using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Hanys.IntegrationTests.Monitoring.Prometheus;

/// <summary>
/// A real Prometheus, the version pinned in deploy/docker-compose.yml, running the repository's
/// own prometheus.yml, recording rules and promtool rule tests. Requires Docker.
/// </summary>
public sealed partial class PrometheusFixture : IAsyncLifetime
{
    private const int Port = 9090;

    public PrometheusFixture()
    {
        var deploy = Path.Combine(RepositoryRoot(), "deploy");
        Image = "prom/prometheus:v" + PinnedVersion(Path.Combine(deploy, "docker-compose.yml"));

        Container = new ContainerBuilder(Image)
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithResourceMapping(new FileInfo(Path.Combine(deploy, "prometheus", "prometheus.yml")), "/etc/prometheus/")
            .WithResourceMapping(new DirectoryInfo(Path.Combine(deploy, "prometheus", "rules")), "/etc/prometheus/rules/")
            .WithResourceMapping(new DirectoryInfo(Path.Combine(deploy, "prometheus", "tests")), "/etc/prometheus/tests/")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(Port).ForPath("/-/ready")))
            .Build();
    }

    public string Image { get; }

    public IContainer Container { get; }

    public Uri BaseUrl => new($"http://{Container.Hostname}:{Container.GetMappedPublicPort(Port)}/");

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    /// <summary>The image tag is kept in one place: the compose file the homelab actually runs.</summary>
    private static string PinnedVersion(string composeFile)
    {
        var match = PinnedImage().Match(File.ReadAllText(composeFile));
        Assert.True(match.Success, "prom/prometheus image tag not found in " + composeFile);
        return match.Groups[1].Value;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "hanys.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("hanys.slnx not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"image:\s*prom/prometheus:v?(\S+)")]
    private static partial Regex PinnedImage();
}

[CollectionDefinition(Name)]
public sealed class PrometheusCollection : ICollectionFixture<PrometheusFixture>
{
    public const string Name = "Prometheus";
}
