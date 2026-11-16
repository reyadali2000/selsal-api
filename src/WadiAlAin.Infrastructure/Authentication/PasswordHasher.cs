using System.Security.Cryptography;
using System.Text;

namespace WadiAlAin.Infrastructure.Authentication
{
    /// <summary>
    /// تشفير كلمات المرور:
    /// - الصيغة الحالية (v2): PBKDF2-HMACSHA256 بملح عشوائي لكل مستخدم بالشكل: v2${iterations}${saltBase64}${hashBase64}
    /// - الصيغة القديمة (legacy): SHA-256 بملح ثابت، مدعومة للتحقق فقط لغرض الترقية التلقائية عند أول دخول ناجح.
    /// </summary>
    public static class PasswordHasher
    {
        private const string LegacySalt = "w4t3r_A1n_s3cur1ty_2026";
        private const string V2Prefix = "v2";
        private const int SaltSize = 16;
        private const int HashSize = 32;
        private const int Iterations = 100_000;

        public static string HashPassword(string password)
        {
            var pwd = (password ?? string.Empty).Trim();
            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(pwd, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
            return $"{V2Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        public static bool VerifyPassword(string password, string storedHash)
            => VerifyPassword(password, storedHash, out _);

        /// <summary>
        /// يتحقق من كلمة المرور، ويُرجع needsRehash = true إذا كان الهاش المخزن بالصيغة القديمة أو بعدد تكرارات أقل من الحالي.
        /// </summary>
        public static bool VerifyPassword(string password, string storedHash, out bool needsRehash)
        {
            needsRehash = false;
            if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(storedHash))
                return false;

            var stored = storedHash.Trim();
            var pwd = password.Trim();

            if (stored.StartsWith(V2Prefix + "$", StringComparison.Ordinal))
            {
                var parts = stored.Split('$');
                if (parts.Length != 4 || !int.TryParse(parts[1], out int iterations) || iterations <= 0)
                    return false;

                byte[] salt, expected;
                try
                {
                    salt = Convert.FromBase64String(parts[2]);
                    expected = Convert.FromBase64String(parts[3]);
                }
                catch (FormatException)
                {
                    return false;
                }

                byte[] actual = Rfc2898DeriveBytes.Pbkdf2(pwd, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
                bool ok = CryptographicOperations.FixedTimeEquals(actual, expected);
                if (ok && iterations < Iterations) needsRehash = true;
                return ok;
            }

            // الصيغة القديمة (SHA-256 بملح ثابت)
            var legacy = ComputeLegacyHash(pwd);
            bool legacyOk = CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(legacy),
                Encoding.ASCII.GetBytes(stored.ToLowerInvariant()));
            if (legacyOk) needsRehash = true;
            return legacyOk;
        }

        private static string ComputeLegacyHash(string trimmedPassword)
        {
            using var sha256 = SHA256.Create();
            var bytes = Encoding.UTF8.GetBytes($"{LegacySalt}:{trimmedPassword}");
            return Convert.ToHexString(sha256.ComputeHash(bytes)).ToLowerInvariant();
        }
    }
}
