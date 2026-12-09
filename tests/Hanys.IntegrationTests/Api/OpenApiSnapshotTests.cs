using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hanys.IntegrationTests.Api;

/// <summary>
/// The published contract, <c>docs/api/openapi-v1.json</c>, must match what the app serves.
/// Any API change therefore shows up as a diff of that file in the pull request, where a
/// breaking change is easy to spot. To accept a change, run the tests with
/// <c>HANYS_UPDATE_OPENAPI=1</c> and commit the updated file.
/// </summary>
public sealed class OpenApiSnapshotTests
{
    private const string UpdateVariable = "HANYS_UPDATE_OPENAPI";

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [Fact]
    public async Task The_published_openapi_document_is_up_to_date()
    {
        await using var factory = ApiFactory.Create();
        var served = Normalize(await factory.CreateClient().GetStringAsync("/api/openapi/v1.json"));
        var path = Path.Combine(RepositoryRoot(), "docs", "api", "openapi-v1.json");

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, served);
            return;
        }

        Assert.True(File.Exists(path), $"{path} is missing. Run the tests with {UpdateVariable}=1 to create it.");
        var published = Normalize(await File.ReadAllTextAsync(path));
        Assert.True(published == served,
            $"The API changed but docs/api/openapi-v1.json didn't. Review the change, then run the tests with {UpdateVariable}=1 and commit the file.");
    }

    /// <summary>Same formatting and line endings whatever wrote it, so only real changes differ.</summary>
    private static string Normalize(string json) =>
        JsonNode.Parse(json)!.ToJsonString(Indented).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "hanys.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Couldn't find the repository root (hanys.slnx).");
    }
}
