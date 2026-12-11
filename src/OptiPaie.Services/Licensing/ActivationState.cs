using System;
using System.Globalization;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Licensing;

namespace OptiPaie.Services.Licensing
{
    /// <summary>
    /// <see cref="IActivationState"/> stored in the local settings key/value table — a
    /// plain, DPAPI-independent flag, so it survives the very failures (unreadable encrypted
    /// cache, device-id drift) that used to lock out an already-activated customer.
    /// </summary>
    public sealed class ActivationState : IActivationState
    {
        private const string KeyCompleted = "Activation.Completed";
        private const string KeyCompletedAt = "Activation.CompletedAtUtc";

        private readonly ISettingsService _settings;
        private readonly string[] _markFiles;

        public ActivationState(ISettingsService settings) : this(settings, null)
        {
        }

        /// <param name="markFiles">1.62.0: copies of the mark kept OUTSIDE the database (the data folder, and the machine's
        /// program-data folder for a normal install), so a lost or restored database never brings back the licence screen.</param>
        public ActivationState(ISettingsService settings, System.Collections.Generic.IEnumerable<string> markFiles)
        {
            _settings = Guard.AgainstNull(settings, nameof(settings));
            _markFiles = markFiles == null ? new string[0] : System.Linq.Enumerable.ToArray(markFiles);
        }

        /// <summary>True when one of the copies outside the database exists.</summary>
        public bool HasMarkFile
        {
            get
            {
                foreach (string f in _markFiles)
                {
                    try { if (System.IO.File.Exists(f)) return true; }
                    catch { /* an unreadable folder is simply not a mark */ }
                }
                return false;
            }
        }

        private void WriteMarkFiles()
        {
            foreach (string f in _markFiles)
            {
                try
                {
                    if (System.IO.File.Exists(f)) continue;
                    string dir = System.IO.Path.GetDirectoryName(f);
                    if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.WriteAllText(f, "OptiPaie PRO activated " + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                }
                catch { /* best effort: the database mark still holds */ }
            }
        }

        public bool IsActivated
        {
            get
            {
                bool inDatabase;
                try { inDatabase = _settings.Get(KeyCompleted, null) == "1"; }
                catch { inDatabase = false; }
                if (inDatabase) return true;
                if (!HasMarkFile) return false;
                MarkActivated(); // the database lost its mark (restored backup, damaged settings): put it back
                return true;
            }
        }

        public void MarkActivated()
        {
            try
            {
                WriteMarkFiles();
                if (_settings.Get(KeyCompleted, null) == "1")
                {
                    return; // already recorded
                }

                _settings.Set(KeyCompleted, "1");
                _settings.Set(KeyCompletedAt, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            }
            catch
            {
                // Best-effort: if we cannot persist the marker, the license cache still gates
                // the app, so nothing is weakened — the customer may just be asked once more.
            }
        }
    }
}
