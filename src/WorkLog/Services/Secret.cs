using System.Security.Cryptography;
using System.Text;

namespace WorkLog.Services;

/// <summary>
/// Windows DPAPI (current user). The encrypted value only opens for this Windows user on this PC,
/// so a copied database or an emailed backup never carries a usable password.
/// </summary>
public static class Secret
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("WorkLog.v1");

    public static string Protect(string plain) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    /// <summary>Null when missing, or saved on another PC / Windows user.</summary>
    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }
}
