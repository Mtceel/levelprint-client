using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;

namespace Stapel.Client;

public record AuthToken(string Bearer, string? Username, DateTimeOffset ExpiresOn);

/// <summary>
/// Microsoft (Entra) sign-in for the laptop client. One interactive sign-in via the system browser,
/// after which the refresh token in the encrypted cache keeps renewing silently — the user never has
/// to log in again. When no API scope is configured we send the id token (audience = ClientId); with
/// an exposed API scope we send its access token instead.
/// </summary>
public class AuthService
{
    private readonly IPublicClientApplication _app;
    private readonly string[] _scopes;
    private readonly bool _useIdToken;

    public AuthService(ClientConfig cfg)
    {
        _app = PublicClientApplicationBuilder.Create(cfg.ClientId)
            .WithAuthority($"https://login.microsoftonline.com/{cfg.TenantId}")
            .WithRedirectUri("http://localhost")
            .Build();

        if (!string.IsNullOrWhiteSpace(cfg.ApiScope))
        {
            _scopes = new[] { cfg.ApiScope };
            _useIdToken = false;
        }
        else
        {
            // A non-reserved scope is required by MSAL; User.Read is user-consentable. We don't use the
            // resulting Graph access token — we send the id token (audience = our ClientId).
            _scopes = new[] { "User.Read" };
            _useIdToken = true;
        }
    }

    /// <summary>Attach the encrypted, persistent token cache. Call once at startup.</summary>
    public async Task InitAsync()
    {
        var props = new StorageCreationPropertiesBuilder("msal.cache", Paths.Cache).Build();
        var helper = await MsalCacheHelper.CreateAsync(props);
        helper.RegisterCache(_app.UserTokenCache);
    }

    /// <summary>A token without any prompt, or null when an interactive sign-in is needed.</summary>
    public async Task<AuthToken?> GetSilentAsync()
    {
        var accounts = await _app.GetAccountsAsync();
        var account = accounts.FirstOrDefault();
        if (account is null) return null;
        try
        {
            var r = await _app.AcquireTokenSilent(_scopes, account).ExecuteAsync();
            // MSAL only looks at the access token's lifetime. The id token (what we send) lives ~1 h and can
            // already be expired while the cached access token is still valid -> the server refuses it and
            // the app shows "Printen: onbekend". Force a refresh when the id token is (almost) expired.
            if (_useIdToken && IdTokenExpiresSoon(r))
            {
                try { r = await _app.AcquireTokenSilent(_scopes, account).WithForceRefresh(true).ExecuteAsync(); }
                catch (Exception ex) when (ex is not MsalUiRequiredException && !IdTokenExpired(r))
                {
                    // No network right now (laptop just woke up): the current token is still valid for a few minutes.
                }
            }
            return ToToken(r);
        }
        catch (MsalUiRequiredException)
        {
            return null;                                    // really signed out (refresh token gone/revoked)
        }
        // Any other error (no network, Microsoft unreachable) is thrown: the caller treats it as
        // "signed in, but offline" - NOT as signed out, so nobody is asked to sign in again for nothing.
    }

    /// <summary>Is there a signed-in account in the cache (works offline)?</summary>
    public async Task<bool> HasAccountAsync() => (await _app.GetAccountsAsync()).Any();

    /// <summary>Interactive sign-in (opens the system browser). Returns null if the user cancels.</summary>
    public async Task<AuthToken?> SignInAsync()
    {
        try
        {
            var r = await _app.AcquireTokenInteractive(_scopes)
                .WithUseEmbeddedWebView(false)
                .WithPrompt(Prompt.SelectAccount)
                .ExecuteAsync();
            return ToToken(r);
        }
        catch (MsalException)
        {
            return null;
        }
    }

    public async Task SignOutAsync()
    {
        foreach (var a in await _app.GetAccountsAsync())
            await _app.RemoveAsync(a);
    }

    private static bool IdTokenExpiresSoon(AuthenticationResult r)
    {
        var exp = r.ClaimsPrincipal?.FindFirst("exp")?.Value;
        if (r.IdToken is null || !long.TryParse(exp, out var secs)) return r.IdToken is null;
        return DateTimeOffset.FromUnixTimeSeconds(secs) < DateTimeOffset.UtcNow.AddMinutes(5);
    }

    private static bool IdTokenExpired(AuthenticationResult r)
    {
        var exp = r.ClaimsPrincipal?.FindFirst("exp")?.Value;
        return r.IdToken is null || !long.TryParse(exp, out var secs) || DateTimeOffset.FromUnixTimeSeconds(secs) <= DateTimeOffset.UtcNow;
    }

    private AuthToken ToToken(AuthenticationResult r) =>
        new(_useIdToken ? r.IdToken ?? r.AccessToken : r.AccessToken, r.Account?.Username, r.ExpiresOn);
}
