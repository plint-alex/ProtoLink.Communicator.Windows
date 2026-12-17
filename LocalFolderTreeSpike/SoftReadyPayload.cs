using System.Security.Cryptography;
using System.Text;

namespace LocalFolderTreeSpike;

/// <summary>Soft Ready disposable bodies + SHA-256 hex for LBS1 Apply fixtures.</summary>
public static class SoftReadyPayload
{
    public static readonly byte[] IntentionalUpdate = Encoding.UTF8.GetBytes("lbs1-intentional-update-body");
    public static readonly byte[] CloudOnly = Encoding.UTF8.GetBytes("add!");

    public static string Hash(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
    }

    public static CloudFileSnapshot File(string relativePath, byte[] payload) =>
        new()
        {
            RelativePath = relativePath,
            SizeBytes = payload.LongLength,
            ContentHash = Hash(payload),
            Payload = payload
        };
}
