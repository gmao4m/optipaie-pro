using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Licensing;

namespace OptiPaie.Services.Licensing
{
    /// <summary>
    /// 1.56.0 — the grant kept OUTSIDE the database, in one or more files (the data folder, and for the
    /// normal install also the machine's shared program-data folder, so restoring an old backup or
    /// losing the database never loses the licence).
    /// <para>
    /// Sealed with Windows DPAPI in MACHINE scope: it opens on this Windows installation for any of
    /// its users (a password reset, a new Windows account or a rebuilt profile do not lose it), and
    /// it does not open on another PC — so copying the data folder to another PC grants nothing.
    /// </para>
    /// Reads take the newest readable copy; writes go to every path and never throw.
    /// </summary>
    public sealed class LicenseGrantFile : ILicenseGrant
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OptiPaie.PRO.LicenceGrant.v1");
        private readonly IReadOnlyList<string> _paths;
        private readonly ILogger _logger;

        public LicenseGrantFile(IEnumerable<string> paths, ILogger logger)
        {
            var list = new List<string>();
            foreach (string p in paths ?? Array.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(p) && !list.Contains(p)) list.Add(p);
            }
            _paths = list;
            _logger = logger;
        }

        public IReadOnlyList<string> Paths => _paths;

        public LicenseGrantRecord Read()
        {
            LicenseGrantRecord best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string path in _paths)
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    byte[] sealedBytes = File.ReadAllBytes(path);
                    byte[] plain = ProtectedData.Unprotect(sealedBytes, Entropy, DataProtectionScope.LocalMachine);
                    var record = JsonConvert.DeserializeObject<LicenseGrantRecord>(Encoding.UTF8.GetString(plain));
                    if (record == null || string.IsNullOrWhiteSpace(record.Token)) continue;
                    DateTime written = File.GetLastWriteTimeUtc(path);
                    if (best == null || written > bestTime) { best = record; bestTime = written; }
                }
                catch (Exception ex)
                {
                    // Another PC's copy, a damaged file, a locked folder: no extra information, nothing more.
                    _logger?.Info("Licence grant copy not readable (" + Path.GetFileName(path) + "): " + ex.GetType().Name);
                }
            }
            return best;
        }

        public bool Write(LicenseGrantRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.Token)) return false;
            byte[] sealedBytes;
            try
            {
                byte[] plain = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(record));
                sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine);
            }
            catch (Exception ex)
            {
                _logger?.Warn("Licence grant could not be sealed: " + ex.GetType().Name);
                return false;
            }

            bool any = false;
            foreach (string path in _paths)
            {
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    if (File.Exists(path))
                    {
                        byte[] existing = File.ReadAllBytes(path);
                        if (SameContent(existing, record)) { any = true; continue; }
                    }
                    string tmp = path + ".tmp";
                    File.WriteAllBytes(tmp, sealedBytes);
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                    any = true;
                }
                catch (Exception ex)
                {
                    // Read-only file or folder, full disk, permissions: the licence stays where it already is.
                    _logger?.Info("Licence grant copy not written (" + Path.GetFileName(path) + "): " + ex.GetType().Name);
                    try { if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp"); } catch { }
                }
            }
            return any;
        }

        public void Clear()
        {
            foreach (string path in _paths)
            {
                try { if (File.Exists(path)) File.Delete(path); }
                catch (Exception ex) { _logger?.Info("Licence grant copy not removed (" + Path.GetFileName(path) + "): " + ex.GetType().Name); }
            }
        }

        private static bool SameContent(byte[] existingSealed, LicenseGrantRecord record)
        {
            try
            {
                byte[] plain = ProtectedData.Unprotect(existingSealed, Entropy, DataProtectionScope.LocalMachine);
                var old = JsonConvert.DeserializeObject<LicenseGrantRecord>(Encoding.UTF8.GetString(plain));
                return old != null && old.Token == record.Token && old.DeviceId == record.DeviceId;
            }
            catch
            {
                return false;
            }
        }
    }
}
