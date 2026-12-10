using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hanys.Application.Features.Audit;
using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Features.Maintenance;
using Hanys.Application.Features.Projects;
using Hanys.Contracts.Requests;
using Hanys.Domain.Entities;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Authentication;
using Hanys.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Admin;

/// <summary>The admin area, audit log and maintenance mode, through the real app and PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AdminDashboardTests(PostgresFixture postgres) : IAsyncLifetime
{
    private AuthTestHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = new AuthTestHost(postgres.ConnectionString);
        _host.CreateBrowser().Dispose(); // Starts the app, which applies migrations.
        await ResetAsync();
        await WaitForMaintenanceLoadedAsync(_host);
    }

    public async Task DisposeAsync()
    {
        // The database is shared by the collection: never leave the site closed for other tests.
        await ResetAsync();
        await _host.DisposeAsync();
    }

    private async Task ResetAsync()
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.MaintenanceModes.ExecuteDeleteAsync();
        await db.AuditLogEntries.ExecuteDeleteAsync();
        await db.Users.ExecuteDeleteAsync();
        _host.Factory.Services.GetRequiredService<MaintenanceState>().Apply(MaintenanceStatus.Off);
    }

    private static async Task WaitForMaintenanceLoadedAsync(AuthTestHost host)
    {
        var state = host.Factory.Services.GetRequiredService<MaintenanceState>();
        for (var i = 0; i < 500 && !state.IsLoaded; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(state.IsLoaded, "The maintenance setting was never loaded.");
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private Task<List<AuditLogEntry>> AuditAsync() => InScopeAsync(services =>
        services.GetRequiredService<ApplicationDbContext>().AuditLogEntries.AsNoTracking().OrderBy(entry => entry.OccurredAtUtc).ToListAsync());

    private async Task<HttpClient> SignedInAdminAsync()
    {
        var browser = _host.CreateBrowser();
        await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId, login: "octo-admin");
        return browser;
    }

    [Theory]
    [InlineData("/admin", "Application health", "Monitoring health", "Repository sync", "Maintenance mode")]
    [InlineData("/admin/projects", "New project", "Projects")]
    [InlineData("/admin/blog", "New post", "Blog")]
    [InlineData("/admin/blog/new", "New post", "Save draft")]
    [InlineData("/admin/repositories", "Sync now", "Repositories")]
    [InlineData("/admin/audit", "Audit log", "auth.signed_in")]
    [InlineData("/admin/infrastructure", "Infrastructure", "No management agent configured")]
    public async Task Admin_pages_render_for_a_signed_in_admin(string path, params string[] expected)
    {
        using var browser = await SignedInAdminAsync();

        var response = await browser.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.All(expected, text => Assert.Contains(text, html));
    }

    [Theory]
    [InlineData("/admin/projects")]
    [InlineData("/admin/blog")]
    [InlineData("/admin/blog/new")]
    [InlineData("/admin/repositories")]
    [InlineData("/admin/audit")]
    [InlineData("/admin/infrastructure")]
    public async Task Admin_sections_are_closed_to_anonymous_visitors(string path)
    {
        using var browser = _host.CreateBrowser();

        var response = await browser.GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/login", response.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task Sign_ins_refusals_and_sign_outs_are_audited()
    {
        using (var stranger = _host.CreateBrowser())
        {
            await _host.SignInAsync(stranger, gitHubId: 999, login: "stranger");
        }

        using var browser = await SignedInAdminAsync();
        var token = await AuthTestHost.GetFormTokenAsync(browser, "/admin");
        await browser.PostAsync("/account/logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        }));

        var entries = await AuditAsync();
        Assert.Equal([AuditActions.SignInDenied, AuditActions.SignedIn, AuditActions.SignedOut], entries.Select(entry => entry.Action));
        Assert.Equal(("stranger", "github:999", (Guid?)null), (entries[0].ActorName, entries[0].Target!, entries[0].ActorId));
        Assert.All(entries.Skip(1), entry => Assert.Equal("octo-admin", entry.ActorName));
        Assert.NotNull(entries[1].ActorId);
    }

    [Fact]
    public async Task Maintenance_mode_closes_the_public_site_but_not_admin_sign_in_or_health()
    {
        await InScopeAsync(services => services.GetRequiredService<MaintenanceService>().SetAsync(true, "Upgrading <b>things</b>."));
        using var visitor = _host.CreateBrowser();

        var home = await visitor.GetAsync("/");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, home.StatusCode);
        Assert.Equal("300", home.Headers.GetValues("Retry-After").Single());
        var html = await home.Content.ReadAsStringAsync();
        Assert.Contains("Upgrading &lt;b&gt;things&lt;/b&gt;.", html);
        Assert.DoesNotContain("<b>things</b>", html);

        var api = await visitor.GetAsync("/api/v1/status");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, api.StatusCode);
        Assert.Equal("application/problem+json", api.Content.Headers.ContentType?.MediaType);
        Assert.Equal("maintenance", (await api.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/account/login")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await visitor.GetAsync("/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/favicon.png")).StatusCode);

        using var admin = await SignedInAdminAsync();
        var adminHome = await admin.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, adminHome.StatusCode);
        Assert.Contains("Maintenance mode is on", await adminHome.Content.ReadAsStringAsync());

        await InScopeAsync(services => services.GetRequiredService<MaintenanceService>().SetAsync(false, null));
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/")).StatusCode);
        Assert.Equal(
            [AuditActions.MaintenanceEnabled, AuditActions.MaintenanceDisabled],
            (await AuditAsync()).Where(entry => entry.Action.StartsWith("maintenance.", StringComparison.Ordinal)).Select(entry => entry.Action));
    }

    [Fact]
    public async Task Maintenance_mode_survives_a_restart()
    {
        await InScopeAsync(services => services.GetRequiredService<MaintenanceService>().SetAsync(true, null));

        await using var restarted = new AuthTestHost(postgres.ConnectionString);
        using var visitor = restarted.CreateBrowser();
        await WaitForMaintenanceLoadedAsync(restarted);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await visitor.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task A_project_change_and_its_audit_entry_are_saved_together()
    {
        var slug = $"audited-{Guid.NewGuid():N}"[..30];

        await InScopeAsync(services => services.GetRequiredService<IProjectService>()
            .CreateAsync(new CreateProjectRequest("Audited", slug, "Created in a test.", null, 0)));

        var entry = Assert.Single(await AuditAsync());
        Assert.Equal((AuditActions.ProjectCreated, slug, "system"), (entry.Action, entry.Target!, entry.ActorName));
    }

    [Fact]
    public async Task A_custom_repository_description_replaces_GitHubs_on_the_public_list_at_once()
    {
        var gitHubId = Random.Shared.NextInt64(1_000_000, long.MaxValue);
        var name = $"repo-{gitHubId}";
        await InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            db.SourceRepositories.Add(SourceRepository.Create(gitHubId, new SourceRepositoryInfo(
                name, $"octo-dev/{name}", "From GitHub.", new Uri($"https://github.com/octo-dev/{name}"), null, null, [],
                0, 0, 0, 0, false, false, "main", DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow), DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync();
        });

        // Read once so the list is cached, then change it.
        Assert.Equal("From GitHub.", await PublicDescriptionAsync());
        var result = await InScopeAsync(services =>
            services.GetRequiredService<RepositoryAdministration>().SetDescriptionAsync(gitHubId, "Written by me."));

        Assert.True(result.IsSuccess);
        Assert.Equal("Written by me.", await PublicDescriptionAsync());

        Task<string?> PublicDescriptionAsync() => InScopeAsync(async services =>
            (await services.GetRequiredService<IRepositoryQueries>().GetRepositoriesAsync())
            .Single(repository => repository.Name == name).Description);
    }
}
