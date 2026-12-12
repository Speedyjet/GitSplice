using System.Security.Cryptography;
using System.Text;

namespace GitSplice.App.Services;

/// <summary>Keeps the GitHub token encrypted for the current Windows user (DPAPI).</summary>
public static class TokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GitSplice.GitHub.v1");

    public static string? Protect(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var bytes = Encoding.UTF8.GetBytes(token.Trim());
        if (OperatingSystem.IsWindows())
            bytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
        return (OperatingSystem.IsWindows() ? "dpapi:" : "plain:") + Convert.ToBase64String(bytes);
    }

    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            if (stored.StartsWith("dpapi:") && OperatingSystem.IsWindows())
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), Entropy, DataProtectionScope.CurrentUser));
            if (stored.StartsWith("plain:"))
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[6..]));
        }
        catch { }
        return null;
    }
}
