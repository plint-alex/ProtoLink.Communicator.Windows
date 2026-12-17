using System.IO;
using System.Security.Cryptography;

namespace LocalFolderTreeSpike;

/// <summary>SHA-256 hex of file bytes. Folders are not hashed.</summary>
public static class ContentHasher
{
    public static string? HashFileOrNull(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(filePath);
            var hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
