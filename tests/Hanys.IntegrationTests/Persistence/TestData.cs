using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.IntegrationTests.Persistence;

internal static class TestData
{
    private const long GiB = 1024L * 1024 * 1024;

    public static Slug UniqueSlug(string prefix) => Slug.Create($"{prefix}-{Guid.NewGuid():N}");

    public static ServiceNode Node(string name, DateTimeOffset? now = null) =>
        ServiceNode.Create(name, UniqueSlug(name), description: null, now ?? DateTimeOffset.UtcNow);

    public static Project Project(Slug? slug = null, int displayOrder = 0, string name = "Hanys") =>
        Domain.Entities.Project.Create(
            name,
            slug ?? UniqueSlug("project"),
            "Portfolio and homelab dashboard.",
            new Uri("https://github.com/OrlowskiDaniel/Hanys"),
            displayOrder,
            DateTimeOffset.UtcNow);

    public static ServerMetric Metric(Guid nodeId, DateTimeOffset recordedAt, double cpu = 12.5, TimeSpan? uptime = null) =>
        ServerMetric.Record(
            nodeId,
            recordedAt,
            Percentage.Create(cpu),
            ResourceUsage.Create(4 * GiB, 16 * GiB),
            ResourceUsage.Create(100 * GiB, 500 * GiB),
            uptime ?? TimeSpan.FromHours(1));
}
