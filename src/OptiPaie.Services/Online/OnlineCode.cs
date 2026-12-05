using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace OptiPaie.Services.Online
{
    /// <summary>
    /// One online user's code, and everything derived from it (1.54.0). The code holds 120 random bits. Two values
    /// come out of it: a TOKEN the server uses to recognise the user, and a KEY that never leaves the two PCs.
    /// Knowing the token (or the whole server) does not give the key.
    /// </summary>
    public sealed class OnlineCode
    {
        private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I
        private const int SecretLength = 24; // + 1 check character = 5 groups of 5
        private readonly byte[] _key;

        private OnlineCode(string plain)
        {
            Text = string.Join("-", Enumerable.Range(0, 5).Select(i => plain.Substring(i * 5, 5)));
            byte[] secret = Encoding.ASCII.GetBytes(plain.Substring(0, SecretLength));
            Token = Hex(Derive(secret, "token"));
            TokenHash = Hex(Sha(Encoding.UTF8.GetBytes(Token)));
            _key = Derive(secret, "data");
        }

        public string Text { get; }
        public string Token { get; }
        public string TokenHash { get; }

        public static OnlineCode New()
        {
            var b = new byte[SecretLength];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            string s = new string(b.Select(x => Alphabet[x & 31]).ToArray());
            return new OnlineCode(s + Check(s));
        }

        /// <summary>Reads a typed or pasted code (spaces, dashes and small letters do not matter). Null = mistyped.</summary>
        public static OnlineCode Parse(string typed)
        {
            string s = new string((typed ?? string.Empty).ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (s.Length != SecretLength + 1 || s.Any(c => Alphabet.IndexOf(c) < 0)) return null;
            return s[SecretLength] == Check(s.Substring(0, SecretLength)) ? new OnlineCode(s) : null;
        }

        private static char Check(string s) => Alphabet[Sha(Encoding.ASCII.GetBytes(s))[0] & 31];

        /// <summary>AES-256-GCM. <paramref name="purpose"/> is bound to the block: it opens for nothing else.</summary>
        public byte[] Seal(byte[] data, string purpose)
        {
            var nonce = new byte[12];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(nonce);
            return nonce.Concat(Gcm(true, nonce, data, 0, data.Length, purpose)).ToArray();
        }

        /// <summary>Opens a block, or throws when it was changed, or was made for something else.</summary>
        public byte[] Open(byte[] block, string purpose)
        {
            if (block == null || block.Length < 28) throw new CryptographicException("Short block.");
            try { return Gcm(false, block.Take(12).ToArray(), block, 12, block.Length - 12, purpose); }
            catch (Org.BouncyCastle.Crypto.CryptoException ex) { throw new CryptographicException("Block refused.", ex); }
        }

        private byte[] Gcm(bool seal, byte[] nonce, byte[] data, int offset, int length, string purpose)
        {
            var cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(seal, new AeadParameters(new KeyParameter(_key), 128, nonce, Encoding.UTF8.GetBytes("optipaie-online-1|" + purpose)));
            var result = new byte[cipher.GetOutputSize(length)];
            int n = cipher.ProcessBytes(data, offset, length, result, 0);
            n += cipher.DoFinal(result, n);
            if (n != result.Length) Array.Resize(ref result, n);
            return result;
        }

        /// <summary>The channel of the open connection he and the administrator meet on: one per allowed PC, nobody can guess it.</summary>
        public string Topic(string deviceHash) => "online-" + Hex(Sha(Encoding.UTF8.GetBytes(Token + "|line|" + deviceHash))).Substring(0, 40);

        private static byte[] Derive(byte[] secret, string use)
        {
            var h = new HkdfBytesGenerator(new Sha256Digest());
            h.Init(new HkdfParameters(secret, Encoding.ASCII.GetBytes("OptiPaie PRO online"), Encoding.ASCII.GetBytes(use)));
            var r = new byte[32];
            h.GenerateBytes(r, 0, r.Length);
            return r;
        }

        private static byte[] Sha(byte[] b) { using (SHA256 s = SHA256.Create()) return s.ComputeHash(b); }

        /// <summary>SHA-256 as text (this PC's identity, hashed with the code so the server cannot recognise it).</summary>
        public string DeviceHash(string deviceId) => Hex(Sha(Encoding.UTF8.GetBytes(Token + "|" + deviceId)));

        private static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", string.Empty).ToLowerInvariant();
    }
}
