using System.Security.Claims;
using Hanys.Application.Interfaces.Identity;
using Microsoft.AspNetCore.Components.Authorization;

namespace Hanys.Web.Security.Authentication;

/// <summary>
/// The signed-in user, for the audit log. Admin pages run on a Blazor circuit, where the
/// authentication state provider knows the user. Plain HTTP endpoints have no circuit, so the
/// request's own user is used there.
/// </summary>
internal sealed class CurrentActor(
    AuthenticationStateProvider authenticationState,
    IHttpContextAccessor httpContextAccessor) : ICurrentActor
{
    public async Task<Actor> GetAsync(CancellationToken cancellationToken = default)
    {
        ClaimsPrincipal? user;
        try
        {
            user = (await authenticationState.GetAuthenticationStateAsync()).User;
        }
        catch (InvalidOperationException)
        {
            // Not on a circuit: the provider was never given an authentication state.
            user = httpContextAccessor.HttpContext?.User;
        }

        return From(user);
    }

    public static Actor From(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
        {
            return Actor.System;
        }

        var id = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : (Guid?)null;
        return new Actor(id, user.Identity.Name ?? "unknown");
    }
}
