using System.Security.Cryptography;
using System.Text;

namespace InterviewGptBridge.Services;

/// <summary>
/// Encrypts the proxy password so that it never sits in settings.json as readable text.
/// </summary>
/// <remarks>
/// Protection is bound to the current Windows user, so the stored value is useless if the
/// settings file is copied to another machine or opened by another account. A value that
/// cannot be decrypted is treated as absent rather than as an error, which lets the user
/// simply re-enter it instead of the app failing to start.
/// </remarks>
public static class ProxySecret
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("InterviewGptBridge.Proxy.v1");

    public static string Protect(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return string.Empty;
        }

        try
        {
            var encrypted = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(password),
                Entropy,
                DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }
        catch (CryptographicException)
        {
            return string.Empty;
        }
    }

    public static string Unprotect(string? protectedPassword)
    {
        if (string.IsNullOrWhiteSpace(protectedPassword))
        {
            return string.Empty;
        }

        try
        {
            var decrypted = ProtectedData.Unprotect(
                Convert.FromBase64String(protectedPassword),
                Entropy,
                DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return string.Empty;
        }
    }
}
