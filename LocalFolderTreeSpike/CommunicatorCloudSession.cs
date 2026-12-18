using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalFolderTreeSpike;

/// <summary>
/// Reads the installed Communicator login + maps without reminting SyncEngine.
/// Token is DPAPI CurrentUser <c>token.dat</c>; maps and API base come from the same AppData folder.
/// </summary>
public sealed class CommunicatorCloudSession
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public string ApiBaseAddress { get; init; } = "";

    public string AccessToken { get; init; } = "";

    public Guid UserId { get; init; }

    public IReadOnlyList<CloudSyncMapping> Mappings { get; init; } = Array.Empty<CloudSyncMapping>();

    public static string CommunicatorAppDataDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProtoLinkCommunicator");

    public static CommunicatorCloudSession? TryLoad(string? appDataDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(appDataDirectory)
            ? CommunicatorAppDataDirectory()
            : appDataDirectory;

        var token = TryLoadToken(Path.Combine(dir, "token.dat"));
        if (token is null || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            return null;
        }

        // Keep using the stored access token even near/after ExpirationTime.
        // Communicator owns refresh rotation; the spike must not rotate refresh tokens.

        var apiBase = TryReadApiBase(Path.Combine(dir, "settings.json"));
        if (string.IsNullOrWhiteSpace(apiBase))
        {
            return null;
        }

        return new CommunicatorCloudSession
        {
            ApiBaseAddress = apiBase,
            AccessToken = token.AccessToken,
            UserId = token.UserId,
            Mappings = LoadMappings(Path.Combine(dir, "cloud-sync-mappings.json"))
        };
    }

    public static IReadOnlyList<CloudSyncMapping> LoadMappings(string path)
    {
        if (!File.Exists(path))
        {
            return Array.Empty<CloudSyncMapping>();
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<CloudSyncMapping>>(json, JsonOptions)
                   ?? new List<CloudSyncMapping>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Array.Empty<CloudSyncMapping>();
        }
    }

    private static string? TryReadApiBase(string settingsPath)
    {
        if (!File.Exists(settingsPath))
        {
            return "https://protolink.ru/api";
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (doc.RootElement.TryGetProperty("ApiBaseAddress", out var api)
                || doc.RootElement.TryGetProperty("apiBaseAddress", out api))
            {
                var value = api.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }

        return "https://protolink.ru/api";
    }

    private static TokenFile? TryLoadToken(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var encrypted = File.ReadAllBytes(path);
            var plain = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<TokenFile>(Encoding.UTF8.GetString(plain), JsonOptions);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class TokenFile
    {
        public string AccessToken { get; set; } = "";

        public DateTime ExpirationTime { get; set; }

        public Guid UserId { get; set; }
    }
}
