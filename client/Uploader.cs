using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Stapel.Client;

public enum UploadOutcome
{
    /// <summary>Accepted and held by the server; the local file can be deleted.</summary>
    Sent,
    /// <summary>Server refused: this user may not print via the client. Drop the job.</summary>
    Blocked,
    /// <summary>No (valid) token; the user must sign in. Keep the job.</summary>
    NoAuth,
    /// <summary>Temporary problem (offline, server error). Keep the job and try again later.</summary>
    Retry,
}

public record ClientStatus(bool Allowed, string? User, string? Display);

/// <summary>Server reply to a heartbeat. Allowed is null when not signed in.</summary>
public record HeartbeatResult(bool SignedIn, bool? Allowed, string? User, string? Display, int IntervalSeconds, string? LatestVersion = null);

/// <summary>Talks to the server's /api/client endpoints with the Microsoft bearer token.</summary>
public class Uploader
{
    private readonly AuthService _auth;
    private readonly HttpClient _http;

    public Uploader(ClientConfig cfg, AuthService auth)
    {
        _auth = auth;
        _http = new HttpClient
        {
            BaseAddress = new Uri(cfg.ServerBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromMinutes(5),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LevelPrintClient/" + DeviceInfo.ClientVersion);
    }

    /// <summary>
    /// Report in (online/offline list in the admin). Sends the Microsoft token when there is one, so the
    /// server links the laptop to the user and answers whether printing is allowed. Null when offline.
    /// </summary>
    public async Task<HeartbeatResult?> HeartbeatAsync(AuthToken? token, int queueCount)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "api/client/heartbeat")
            {
                Content = JsonContent.Create(new
                {
                    deviceId = DeviceInfo.DeviceId,
                    machineName = DeviceInfo.MachineName,
                    windowsUser = DeviceInfo.WindowsUser,
                    clientVersion = DeviceInfo.ClientVersion,
                    osVersion = DeviceInfo.OsVersion,
                    queueCount,
                }),
            };
            if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Bearer);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            var dto = await resp.Content.ReadFromJsonAsync<HeartbeatDto>();
            return dto is null ? null : new HeartbeatResult(dto.signedIn, dto.allowed, dto.user, dto.display,
                dto.intervalSeconds <= 0 ? 60 : dto.intervalSeconds, dto.latestVersion);
        }
        catch
        {
            return null;
        }
    }

    private record HeartbeatDto(int intervalSeconds, bool signedIn, bool? allowed, string? user, string? display, string? latestVersion);

    /// <summary>Am I signed in and allowed to print? Null when offline or not signed in.</summary>
    public async Task<ClientStatus?> GetStatusAsync()
    {
        var token = await _auth.GetSilentAsync();
        if (token is null) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "api/client/status");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Bearer);
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return null;
            var dto = await resp.Content.ReadFromJsonAsync<StatusDto>();
            return dto is null ? null : new ClientStatus(dto.allowed, dto.user, dto.display);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// My waiting jobs, recent jobs and usage (GET /api/client/me). Null when offline / not signed in;
    /// <see cref="MyOverview.Unsupported"/> when the server is older and doesn't have the endpoint yet.
    /// </summary>
    public async Task<MyOverview?> GetOverviewAsync()
    {
        AuthToken? token;
        try { token = await _auth.GetSilentAsync(); } catch { return null; }
        if (token is null) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "api/client/me");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Bearer);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var resp = await _http.SendAsync(req, cts.Token);
            if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) return MyOverview.Unsupported;
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<MyOverview>(cancellationToken: cts.Token);
        }
        catch
        {
            return null;
        }
    }

    public async Task<UploadOutcome> UploadAsync(string file, CancellationToken ct)
    {
        var token = await _auth.GetSilentAsync();
        if (token is null) return UploadOutcome.NoAuth;
        try
        {
            using var content = new MultipartFormDataContent();
            var fileContent = new ByteArrayContent(await File.ReadAllBytesAsync(file, ct));
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/postscript");
            content.Add(fileContent, "file", Path.GetFileName(file));
            content.Add(new StringContent(Environment.MachineName), "clientHost");
            var nameFile = SpoolerInfo.NameFile(file);
            if (File.Exists(nameFile))
            {
                var doc = (await File.ReadAllTextAsync(nameFile, ct)).Trim();
                if (doc.Length > 0) content.Add(new StringContent(doc), "documentName");
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, "api/client/jobs") { Content = content };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Bearer);
            using var resp = await _http.SendAsync(req, ct);

            if (resp.IsSuccessStatusCode) return UploadOutcome.Sent;
            return resp.StatusCode switch
            {
                HttpStatusCode.Forbidden => UploadOutcome.Blocked,
                HttpStatusCode.Unauthorized => UploadOutcome.NoAuth,
                _ => UploadOutcome.Retry,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return UploadOutcome.Retry;
        }
    }

    private record StatusDto(bool allowed, string? user, string? display);
}
