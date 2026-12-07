using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace OptiPaie.Admin.Common
{
    /// <summary>
    /// 1.56.0 — THE ESCAPE HATCH. Activation codes made on the owner's own PC, with no server anywhere in
    /// the chain. A code is a licence signed with the owner's OFFLINE key, in exactly the format the
    /// server signs, so the program checks it the same way (its public half is built into the program).
    /// <para>
    /// The private half is created here, once, and never shown: it is kept on this PC sealed for this
    /// Windows user (DPAPI), and copied ONLY into backups the owner makes, each locked with a passphrase
    /// the owner chooses. Nothing in this class ever prints it, logs it or sends it anywhere.
    /// </para>
    /// </summary>
    public static class OfflineCodes
    {
        /// <summary>The public half the desktop program trusts (also in OptiPaie.Desktop LicensingConfig).</summary>
        public const string TrustedPublicKeyHex = OfflineKeyConstants.PublicKeyHex;

        public const string Product = "payroll";

        public static readonly string[] AllModules =
        {
            "payroll", "ats", "attendance", "leave", "loans", "performance", "contracts", "training", "assets", "work_certificate"
        };

        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OptiPaie.PRO.OfflineSigningKey.v1");

        public static string KeyFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OptiPaie PRO Admin");

        public static string KeyFile => Path.Combine(KeyFolder, "offline-signing-key.sealed");

        public static bool HasKey => File.Exists(KeyFile);

        // ---------------------------------------------------------------- the key on this PC

        /// <summary>Creates the offline key on this PC (refuses if one exists). Returns ONLY the public half.</summary>
        public static string CreateKey()
        {
            if (HasKey) throw new InvalidOperationException("Une clé hors ligne existe déjà sur ce PC. Elle n'est jamais remplacée.");
            var seed = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(seed);
            try
            {
                SaveSealed(seed);
                return Hex(new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded());
            }
            finally
            {
                Array.Clear(seed, 0, seed.Length);
            }
        }

        /// <summary>The public half of the key on this PC, or null when there is none / it cannot be opened.</summary>
        public static string PublicKeyOnThisPc()
        {
            byte[] seed = null;
            try
            {
                seed = LoadSeed();
                return seed == null ? null : Hex(new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded());
            }
            catch
            {
                return null;
            }
            finally
            {
                if (seed != null) Array.Clear(seed, 0, seed.Length);
            }
        }

        /// <summary>True when the key on this PC is the one the program trusts.</summary>
        public static bool KeyMatchesProgram =>
            string.Equals(PublicKeyOnThisPc(), TrustedPublicKeyHex, StringComparison.OrdinalIgnoreCase);

        private static void SaveSealed(byte[] seed)
        {
            Directory.CreateDirectory(KeyFolder);
            byte[] sealedBytes = ProtectedData.Protect(seed, Entropy, DataProtectionScope.CurrentUser);
            string tmp = KeyFile + ".tmp";
            File.WriteAllBytes(tmp, sealedBytes);
            if (File.Exists(KeyFile)) File.Replace(tmp, KeyFile, null); else File.Move(tmp, KeyFile);
        }

        private static byte[] LoadSeed()
        {
            if (!HasKey) return null;
            return ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), Entropy, DataProtectionScope.CurrentUser);
        }

        // ---------------------------------------------------------------- backups (owner's passphrase)

        /// <summary>
        /// Writes a backup of the key into <paramref name="file"/>, locked with the owner's passphrase
        /// (PBKDF2-SHA256 600 000 rounds → AES-256 + HMAC-SHA256). Usable on any PC with the passphrase.
        /// </summary>
        public static void ExportBackup(string file, string passphrase)
        {
            if (string.IsNullOrEmpty(passphrase) || passphrase.Length < 10)
                throw new ArgumentException("La phrase secrète doit faire au moins 10 caractères.");
            byte[] seed = LoadSeed() ?? throw new InvalidOperationException("Aucune clé hors ligne sur ce PC.");
            try
            {
                byte[] salt = Random(16), iv = Random(16);
                byte[] encKey, macKey;
                Derive(passphrase, salt, 600000, out encKey, out macKey);
                byte[] ct;
                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey; aes.IV = iv;
                    using (ICryptoTransform t = aes.CreateEncryptor()) ct = t.TransformFinalBlock(seed, 0, seed.Length);
                }
                byte[] mac;
                using (var h = new HMACSHA256(macKey)) mac = h.ComputeHash(Concat(salt, iv, ct));
                var o = new JObject
                {
                    ["kind"] = "OptiPaie PRO offline key backup",
                    ["v"] = 1,
                    ["iter"] = 600000,
                    ["salt"] = Convert.ToBase64String(salt),
                    ["iv"] = Convert.ToBase64String(iv),
                    ["data"] = Convert.ToBase64String(ct),
                    ["mac"] = Convert.ToBase64String(mac),
                    ["publicKey"] = Hex(new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded())
                };
                File.WriteAllText(file, o.ToString(Formatting.Indented), new UTF8Encoding(false));
                // Read it straight back: a backup that cannot be opened is no backup.
                if (!string.Equals(CheckBackup(file, passphrase), (string)o["publicKey"], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("La sauvegarde écrite ne se relit pas correctement.");
            }
            finally
            {
                Array.Clear(seed, 0, seed.Length);
            }
        }

        /// <summary>Opens a backup with the passphrase and returns its public half (null if it does not open).</summary>
        public static string CheckBackup(string file, string passphrase)
        {
            byte[] seed = OpenBackup(file, passphrase);
            if (seed == null) return null;
            try { return Hex(new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded()); }
            finally { Array.Clear(seed, 0, seed.Length); }
        }

        /// <summary>Restores the key on THIS PC from a backup (e.g. a new PC after the old one died).</summary>
        public static string RestoreBackup(string file, string passphrase)
        {
            if (HasKey) throw new InvalidOperationException("Une clé hors ligne existe déjà sur ce PC.");
            byte[] seed = OpenBackup(file, passphrase) ?? throw new InvalidOperationException("Phrase secrète incorrecte ou fichier abîmé.");
            try
            {
                SaveSealed(seed);
                return Hex(new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded());
            }
            finally
            {
                Array.Clear(seed, 0, seed.Length);
            }
        }

        private static byte[] OpenBackup(string file, string passphrase)
        {
            try
            {
                JObject o = JObject.Parse(File.ReadAllText(file));
                byte[] salt = Convert.FromBase64String((string)o["salt"]), iv = Convert.FromBase64String((string)o["iv"]);
                byte[] ct = Convert.FromBase64String((string)o["data"]), mac = Convert.FromBase64String((string)o["mac"]);
                int iter = (int)o["iter"];
                Derive(passphrase ?? string.Empty, salt, iter, out byte[] encKey, out byte[] macKey);
                byte[] expected;
                using (var h = new HMACSHA256(macKey)) expected = h.ComputeHash(Concat(salt, iv, ct));
                if (!expected.SequenceEqual(mac)) return null;
                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey; aes.IV = iv;
                    using (ICryptoTransform t = aes.CreateDecryptor()) return t.TransformFinalBlock(ct, 0, ct.Length);
                }
            }
            catch
            {
                return null;
            }
        }

        private static void Derive(string passphrase, byte[] salt, int iter, out byte[] encKey, out byte[] macKey)
        {
            using (var kdf = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(passphrase), salt, iter, HashAlgorithmName.SHA256))
            {
                byte[] all = kdf.GetBytes(64);
                encKey = all.Take(32).ToArray();
                macKey = all.Skip(32).ToArray();
            }
        }

        // ---------------------------------------------------------------- the activation code

        /// <summary>Cleans what the customer sent: spaces, dashes, lower case.</summary>
        public static string NormalizeDeviceId(string deviceId)
        {
            return new string((deviceId ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }

        /// <summary>
        /// Makes an activation code for ONE PC. <paramref name="months"/> null = lifetime.
        /// <paramref name="multiCompany"/> true = unlimited companies, false = one company.
        /// </summary>
        public static string MakeCode(string deviceId, string companyName, string email, bool multiCompany, int? months, string customerName = null)
        {
            string device = NormalizeDeviceId(deviceId);
            if (device.Length < 16) throw new ArgumentException("Identifiant du poste incomplet.");
            if (string.IsNullOrWhiteSpace(companyName)) throw new ArgumentException("Saisissez le nom de la société.");

            byte[] seed = LoadSeed() ?? throw new InvalidOperationException("Aucune clé hors ligne sur ce PC.");
            try
            {
                DateTime now = DateTime.UtcNow;
                var payload = new JObject
                {
                    ["v"] = 1,
                    ["product"] = Product,
                    ["licenseKey"] = "OFF-" + RandomBlock() + "-" + RandomBlock() + "-" + RandomBlock(),
                    ["companyName"] = companyName.Trim(),
                    ["email"] = (email ?? string.Empty).Trim(),
                    ["customerName"] = string.IsNullOrWhiteSpace(customerName) ? companyName.Trim() : customerName.Trim(),
                    ["deviceId"] = device,
                    ["status"] = "active",
                    ["type"] = months.HasValue ? "annual" : "lifetime",
                    ["maxCompanies"] = multiCompany ? 0 : 1,
                    ["modules"] = new JArray(AllModules.Cast<object>().ToArray()),
                    ["issuedAt"] = now.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                    ["expiresAt"] = months.HasValue ? (JToken)now.AddMonths(months.Value).ToString("yyyy-MM-ddTHH:mm:ss.fffZ") : JValue.CreateNull(),
                    ["issuer"] = "offline"
                };
                string encoded = B64Url(Encoding.UTF8.GetBytes(payload.ToString(Formatting.None)));
                var signer = new Ed25519Signer();
                signer.Init(true, new Ed25519PrivateKeyParameters(seed, 0));
                byte[] message = Encoding.ASCII.GetBytes(encoded);
                signer.BlockUpdate(message, 0, message.Length);
                return encoded + "." + B64Url(signer.GenerateSignature());
            }
            finally
            {
                Array.Clear(seed, 0, seed.Length);
            }
        }

        // ---------------------------------------------------------------- helpers

        private static string RandomBlock()
        {
            const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            byte[] b = Random(4);
            var sb = new StringBuilder();
            foreach (byte x in b) sb.Append(alphabet[x % alphabet.Length]);
            return sb.ToString();
        }

        private static byte[] Random(int n)
        {
            var b = new byte[n];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return b;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        private static string B64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Hex(byte[] data)
        {
            return BitConverter.ToString(data).Replace("-", string.Empty).ToLowerInvariant();
        }
    }
}
