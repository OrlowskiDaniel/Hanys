using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace Hanys.Web.Components.Admin;

/// <summary>
/// Base for admin pages. A Blazor circuit lives as long as the tab is open, so a DbContext from
/// the circuit's own scope would keep tracking (and serving stale) entities across actions. Each
/// action runs in a fresh scope instead, with the circuit's signed-in user handed to it, so the
/// audit log records the right person.
/// </summary>
public abstract class AdminComponentBase : ComponentBase
{
    [Inject] private IServiceScopeFactory ScopeFactory { get; set; } = null!;

    [Inject] private AuthenticationStateProvider AuthenticationState { get; set; } = null!;

    [Inject] private ILogger<AdminComponentBase> Logger { get; set; } = null!;

    /// <summary>Set when an action failed unexpectedly; shown by the page.</summary>
    protected string? UnexpectedError { get; private set; }

    protected async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = ScopeFactory.CreateAsyncScope();
        if (scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>() is IHostEnvironmentAuthenticationStateProvider provider)
        {
            provider.SetAuthenticationState(AuthenticationState.GetAuthenticationStateAsync());
        }

        return await work(scope.ServiceProvider);
    }

    protected Task InScopeAsync(Func<IServiceProvider, Task> work) =>
        InScopeAsync(async services =>
        {
            await work(services);
            return true;
        });

    /// <summary>Runs an action; an unexpected failure is logged and shown instead of breaking the page.</summary>
    protected async Task<bool> TryAsync(Func<Task> action)
    {
        UnexpectedError = null;
        try
        {
            await action();
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "Admin action failed on {Page}", GetType().Name);
            UnexpectedError = "Something went wrong and nothing was changed. Try again; the details are in the server log.";
            return false;
        }
    }
}
