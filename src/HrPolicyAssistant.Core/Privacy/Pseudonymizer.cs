using System.Security.Cryptography;
using System.Text;

namespace HrPolicyAssistant.Core.Privacy;

public interface IPseudonymizer
{
    /// <summary>Stable, non-reversible id for a user. Same input + same key = same output.</summary>
    string Hash(string tenantId, string userId);
}

/// <summary>
/// HMAC-SHA256 with a secret key (Key Vault in production). Unlike a plain SHA-256 of the user id,
/// the hash cannot be reversed by brute-forcing the (small) space of employee object ids without the key.
/// Rotating or deleting the key unlinks all stored records from people.
/// </summary>
public sealed class HmacPseudonymizer : IPseudonymizer
{
    private readonly byte[] _key;

    public HmacPseudonymizer(string base64Key)
    {
        if (string.IsNullOrWhiteSpace(base64Key))
        {
            throw new InvalidOperationException("Privacy:PseudonymizationKey is not configured.");
        }

        _key = Convert.FromBase64String(base64Key);
        if (_key.Length < 32)
        {
            throw new InvalidOperationException("Privacy:PseudonymizationKey must be at least 256 bits.");
        }
    }

    public string Hash(string tenantId, string userId)
    {
        var mac = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{tenantId}\n{userId}"));
        return Convert.ToHexStringLower(mac.AsSpan(0, 16));
    }
}
