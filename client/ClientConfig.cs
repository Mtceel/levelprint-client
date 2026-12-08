using System.Text.Json;

namespace Stapel.Client;

/// <summary>Settings read from appsettings.json next to the executable.</summary>
public class ClientConfig
{
    public string ServerBaseUrl { get; set; } = "https://levelprint.levelx.be";
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    /// <summary>Optional exposed API scope. Empty = use the id token (audience = ClientId).</summary>
    public string ApiScope { get; set; } = "";
    public int ListenPort { get; set; } = 9101;
    public int StatusRefreshSeconds { get; set; } = 300;
    public int QueueRetrySeconds { get; set; } = 60;
    /// <summary>How often the laptop reports in (online/offline in the admin + may-I-print refresh).</summary>
    public int HeartbeatSeconds { get; set; } = 60;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ServerBaseUrl) &&
        !string.IsNullOrWhiteSpace(TenantId) &&
        !string.IsNullOrWhiteSpace(ClientId);

    public static ClientConfig Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(path)) return new ClientConfig();
        try
        {
            var cfg = JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return cfg ?? new ClientConfig();
        }
        catch
        {
            return new ClientConfig();
        }
    }
}

/// <summary>Per-user folders in %LocalAppData%\LevelPrint.</summary>
public static class Paths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LevelPrint");

    /// <summary>Captured jobs waiting to be uploaded (survives a restart/offline).</summary>
    public static string Queue { get; } = Path.Combine(Root, "queue");

    /// <summary>MSAL token cache folder.</summary>
    public static string Cache { get; } = Path.Combine(Root, "cache");

    public static void EnsureAll()
    {
        Directory.CreateDirectory(Queue);
        Directory.CreateDirectory(Cache);
    }
}
