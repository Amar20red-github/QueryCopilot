using System;
using System.Security.Cryptography;
using System.Text;

namespace QueryCopilot.Infrastructure
{
    /// <summary>
    /// Protects sensitive strings (such as API keys) using Windows DPAPI scoped to the current user.
    /// </summary>
    public static class SecretProtector
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("QueryCopilot.SecretProtector.v1");

        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
            {
                return string.Empty;
            }

            byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
            byte[] protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }

        public static string Unprotect(string protectedBase64)
        {
            if (string.IsNullOrWhiteSpace(protectedBase64))
            {
                return string.Empty;
            }

            try
            {
                byte[] protectedBytes = Convert.FromBase64String(protectedBase64);
                byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("Saved API key format is invalid. Please re-enter your API key in Settings.", ex);
            }
            catch (CryptographicException ex)
            {
                throw new InvalidOperationException("Unable to decrypt the saved API key for the current Windows user. Please re-enter your API key in Settings.", ex);
            }
        }
    }
}
