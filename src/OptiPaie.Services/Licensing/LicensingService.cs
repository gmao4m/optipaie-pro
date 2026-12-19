using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OptiPaie.Common.Logging;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Licensing;

namespace OptiPaie.Services.Licensing
{
    /// <summary>
    /// Orchestrates licensing: offline verification at startup, online activation and
    /// synchronization, and an anti clock-rollback guard for dated licences. Holds the
    /// current snapshot in memory and raises <see cref="Changed"/> when it moves.
    /// <para>
    /// 1.56.0 — THE SERVER CAN ONLY GRANT, NEVER TAKE AWAY. A licence is verified once, at
    /// activation; after that the server is never needed again. Any answer from the server that is
    /// not a correctly signed licence for this PC — an error, a timeout, a restriction page, garbage,
    /// an empty answer, a project that no longer exists — means « no new information » and changes
    /// nothing. A correctly signed licence replaces the one already granted ONLY when it grants at
    /// least as much (same or later end date, same or more companies, every module kept). The one
    /// and only way to stop a licence is a correctly signed instruction that says so: status
    /// « revoked » or « suspended », for this same licence key and this same PC.
    /// </para>
    /// <para>
    /// The granted licence lives in two independent places: the database and a sealed grant file
    /// (<see cref="ILicenseGrant"/>). If one cannot be read, the other one is used; the newest signed
    /// licence of the two wins; the session also keeps the last accepted one in memory, so a storage
    /// that refuses writes cannot undo an activation while the program runs.
    /// </para>
    /// Never performs network I/O in its constructor — construction only reads and verifies the
    /// local copies, so the app starts instantly and works offline.
    /// </summary>
    public sealed class LicensingService : ILicensingService
    {
        /// <summary>Prefix of licence keys made by the owner's offline tool: never sent to any server.</summary>
        public const string OfflineKeyPrefix = "OFF-";

        private readonly ILicenseBackend _backend;
        private readonly ISignedLicenseVerifier _verifier;
        private readonly IDeviceIdentity _deviceIdentity;
        private readonly ILicenseStore _store;
        private readonly ILocalCipher _cipher;
        private readonly LicensingOptions _options;
        private readonly ILogger _logger;
        private readonly ILicenseGrant _grant;
        private readonly Func<DateTime> _utcNow;

        private readonly object _gate = new object();
        private readonly string _computedDeviceId;
        private string _deviceId;
        private LicenseSnapshot _current;

        // The signed licence the current snapshot was built from, and the last one accepted this session.
        private SignedLicensePayload _currentPayload;
        private string _memoryToken;

        public LicensingService(
            ILicenseBackend backend,
            ISignedLicenseVerifier verifier,
            IDeviceIdentity deviceIdentity,
            ILicenseStore store,
            ILocalCipher cipher,
            LicensingOptions options,
            ILogger logger,
            ILicenseGrant grant = null,
            Func<DateTime> utcNow = null)
        {
            _backend = Guard.AgainstNull(backend, nameof(backend));
            _verifier = Guard.AgainstNull(verifier, nameof(verifier));
            _deviceIdentity = Guard.AgainstNull(deviceIdentity, nameof(deviceIdentity));
            _store = Guard.AgainstNull(store, nameof(store));
            _cipher = Guard.AgainstNull(cipher, nameof(cipher));
            _options = Guard.AgainstNull(options, nameof(options));
            _logger = Guard.AgainstNull(logger, nameof(logger));
            _grant = grant;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);

            _computedDeviceId = SafeDeviceId();
            _deviceId = ResolveBoundDeviceId(_computedDeviceId);
            _current = BuildFromStore();
        }

        /// <summary>Loads the stored license and decrypts its protected fields (token, key).</summary>
        private StoredLicense LoadDecrypted()
        {
            StoredLicense stored = _store.Load();
            if (stored == null)
            {
                return null;
            }

            // Fields were encrypted at rest; fall back to the raw value for legacy
            // (plaintext) caches so upgrades keep working.
            stored.SignedToken = _cipher.Unprotect(stored.SignedToken) ?? stored.SignedToken;
            stored.LicenseKey = _cipher.Unprotect(stored.LicenseKey) ?? stored.LicenseKey;
            return stored;
        }

        public event EventHandler Changed;

        public LicenseSnapshot Current
        {
            get { lock (_gate) { return _current; } }
        }

        public string DeviceId
        {
            get { lock (_gate) { return _deviceId; } }
        }

        public string StoredLicenceKey
        {
            get
            {
                try
                {
                    StoredLicense stored = LoadDecrypted();
                    return stored != null ? (stored.LicenseKey ?? string.Empty) : string.Empty;
                }
                catch
                {
                    return string.Empty;
                }
            }
        }

        public bool HasStoredLicense
        {
            get
            {
                lock (_gate)
                {
                    if (_currentPayload != null) return true;
                }
                try
                {
                    StoredLicense stored = _store.Load();
                    return stored != null && !string.IsNullOrWhiteSpace(stored.LicenseKey);
                }
                catch
                {
                    return false;
                }
            }
        }

        public LicenseSnapshot Refresh()
        {
            LicenseSnapshot snapshot = BuildFromStore();
            SetCurrent(snapshot);
            return snapshot;
        }

        public async Task<LicenseResult> ActivateAsync(
            string licenseKey, string companyName, string email, CancellationToken cancellationToken)
        {
            if (!_options.IsConfigured)
            {
                return LicenseResult.Create(LicenseResultKind.NotConfigured,
                    "Le service de licence n'est pas configuré.", Current);
            }

            var request = new ActivationRequest
            {
                ProductKey = _options.ProductKey,
                LicenseKey = Normalize(licenseKey),
                DeviceId = DeviceId,
                CompanyName = (companyName ?? string.Empty).Trim(),
                Email = (email ?? string.Empty).Trim(),
                AppVersion = _options.AppVersion
            };

            BackendLicenseResponse response;
            try
            {
                response = await _backend.ActivateAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Warn("Activation could not reach the server: " + ex.Message);
                return LicenseResult.Create(LicenseResultKind.Offline,
                    "Aucune connexion Internet. L'activation nécessite une connexion.", Current);
            }

            if (response == null || !response.Success)
            {
                // Activation is the one moment the server is asked; its refusal is shown to the person
                // activating. It changes NOTHING already granted on this PC.
                return MapError(response ?? new BackendLicenseResponse());
            }

            return PersistAndBuild(response.Token, "activation", quiet: false);
        }

        public LicenseResult ActivateOffline(string code)
        {
            string token = new string((code ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray());
            if (token.Length == 0)
            {
                return LicenseResult.Create(LicenseResultKind.InvalidKey, "Saisissez le code d'activation.", Current);
            }

            if (!_verifier.TryVerify(token, out SignedLicensePayload payload))
            {
                _logger.Warn("Offline activation code refused: signature not valid.");
                return LicenseResult.Create(LicenseResultKind.InvalidKey,
                    "Code d'activation invalide (incomplet ou modifié). Recopiez-le en entier.", Current);
            }

            if (!string.Equals(payload.Product, _options.ProductKey, StringComparison.OrdinalIgnoreCase))
            {
                return LicenseResult.Create(LicenseResultKind.WrongProduct, "Ce code n'appartient pas à ce logiciel.", Current);
            }

            if (!string.Equals(payload.DeviceId, DeviceId, StringComparison.Ordinal))
            {
                _logger.Warn("Offline activation code refused: made for another PC.");
                return LicenseResult.Create(LicenseResultKind.DeviceMismatch,
                    "Ce code a été fait pour un autre poste. Envoyez l'identifiant affiché ici.", Current);
            }

            if (!string.Equals((payload.Status ?? string.Empty).Trim(), "active", StringComparison.OrdinalIgnoreCase))
            {
                return LicenseResult.Create(LicenseResultKind.InvalidKey, "Ce code n'active pas de licence.", Current);
            }

            _logger.Info("Offline activation code accepted (no server involved).");
            return PersistAndBuild(token, "offline activation", quiet: false);
        }

        public async Task<LicenseResult> SynchronizeAsync(CancellationToken cancellationToken)
        {
            // EVERYTHING in here is « no new information » unless the server hands back a correctly signed
            // licence for this PC. No branch below may make a granted licence unusable, except a signed stop.
            try
            {
                if (!_options.IsConfigured)
                {
                    return LicenseResult.Create(LicenseResultKind.NotConfigured, string.Empty, Current);
                }

                string licenseKey;
                lock (_gate)
                {
                    licenseKey = _currentPayload != null ? _currentPayload.LicenseKey : null;
                }

                if (string.IsNullOrWhiteSpace(licenseKey))
                {
                    StoredLicense stored = null;
                    try { stored = LoadDecrypted(); } catch (Exception ex) { _logger.Info("License sync: local copy not readable: " + ex.Message); }
                    licenseKey = stored != null ? stored.LicenseKey : null;
                }

                if (string.IsNullOrWhiteSpace(licenseKey))
                {
                    return LicenseResult.Create(LicenseResultKind.NotActivated, string.Empty, Current);
                }

                // A licence made by the owner's offline tool is unknown to every server: never ask one.
                if (licenseKey.StartsWith(OfflineKeyPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return LicenseResult.Ok(Current);
                }

                var request = new ValidationRequest
                {
                    ProductKey = _options.ProductKey,
                    LicenseKey = licenseKey,
                    DeviceId = DeviceId,
                    AppVersion = _options.AppVersion
                };

                BackendLicenseResponse response;
                try
                {
                    response = await _backend.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Info("License sync: no answer (" + ex.GetType().Name + "). Nothing changes.");
                    return LicenseResult.Create(LicenseResultKind.Offline, string.Empty, Current);
                }

                if (response == null || !response.Success || string.IsNullOrWhiteSpace(response.Token))
                {
                    // 403, 404, 409, 500, 503, a restriction page, garbage, an empty body: none of them is
                    // signed, so none of them can say anything about this licence. Nothing changes.
                    _logger.Info("License sync: unsigned answer (" + (response?.ErrorCode ?? "none") + "). Nothing changes.");
                    return LicenseResult.Create(LicenseResultKind.Offline, string.Empty, Current);
                }

                return PersistAndBuild(response.Token, "synchronization", quiet: true);
            }
            catch (Exception ex)
            {
                _logger.Warn("License sync failed unexpectedly; nothing changes: " + ex.Message);
                return LicenseResult.Create(LicenseResultKind.Offline, string.Empty, Current);
            }
        }

        public async Task<LicenseResult> ActivateModuleAsync(string activationKey, CancellationToken cancellationToken)
        {
            if (!_options.IsConfigured)
            {
                return LicenseResult.Create(LicenseResultKind.NotConfigured,
                    "Le service de licence n'est pas configuré.", Current);
            }

            string licenseKey;
            lock (_gate)
            {
                licenseKey = _currentPayload != null ? _currentPayload.LicenseKey : null;
            }

            if (string.IsNullOrWhiteSpace(licenseKey))
            {
                return LicenseResult.Create(LicenseResultKind.NotActivated,
                    "Activez d'abord une licence avant d'ajouter un module.", Current);
            }

            var request = new ModuleActivationRequest
            {
                ProductKey = _options.ProductKey,
                LicenseKey = licenseKey,
                DeviceId = DeviceId,
                ActivationKey = OnlineKey.Canonical(activationKey),
                AppVersion = _options.AppVersion
            };

            BackendLicenseResponse response;
            try
            {
                response = await _backend.ActivateModuleAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Warn("Module activation could not reach the server: " + ex.Message);
                return LicenseResult.Create(LicenseResultKind.Offline,
                    "Aucune connexion Internet. L'activation d'un module nécessite une connexion.", Current);
            }

            if (response == null || !response.Success)
            {
                return MapError(response ?? new BackendLicenseResponse());
            }

            // Verifies signature + product + device, and stores it only if it grants at least as much.
            return PersistAndBuild(response.Token, "module activation", quiet: false).WithOnline(response.OnlineSeats, response.OnlineUntilUtc, response.OnlineEnding);
        }

        public void Deactivate()
        {
            // The customer's own button — the only thing that removes a granted licence besides a signed stop.
            try
            {
                _store.Clear();
                _logger.Info("License deactivated locally.");
            }
            catch (Exception ex)
            {
                _logger.Warn("Could not clear the local license: " + ex.Message);
            }

            _grant?.Clear();
            lock (_gate)
            {
                _memoryToken = null;
            }

            Refresh();
        }

        // -- internals ---------------------------------------------------------

        /// <summary>
        /// THE rule. Is this correctly signed licence allowed to replace what this PC already holds?
        /// Yes when nothing usable is held; yes when it is a signed stop for the same key and PC; yes when
        /// it grants at least as much; otherwise no — it is kept out, and nothing changes.
        /// </summary>
        public static bool MayReplace(SignedLicensePayload incoming, SignedLicensePayload held, bool heldIsUsable)
        {
            if (incoming == null) return false;
            if (held == null || !heldIsUsable) return true;
            if (IsSignedStop(incoming, held)) return true;
            return GrantsAtLeast(incoming, held);
        }

        /// <summary>A stop is only « revoked » or « suspended », signed, for the same licence key and the same PC.</summary>
        public static bool IsSignedStop(SignedLicensePayload incoming, SignedLicensePayload held)
        {
            string status = (incoming.Status ?? string.Empty).Trim().ToLowerInvariant();
            return (status == "revoked" || status == "suspended")
                && held != null
                && !string.IsNullOrWhiteSpace(incoming.LicenseKey)
                && string.Equals(incoming.LicenseKey.Trim(), (held.LicenseKey ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(incoming.DeviceId, held.DeviceId, StringComparison.Ordinal);
        }

        /// <summary>Active, and at least: the same end date (no end date is the widest), as many companies, every module.</summary>
        public static bool GrantsAtLeast(SignedLicensePayload incoming, SignedLicensePayload held)
        {
            if (!string.Equals((incoming.Status ?? string.Empty).Trim(), "active", StringComparison.OrdinalIgnoreCase)) return false;

            if (!held.ExpiresAt.HasValue && incoming.ExpiresAt.HasValue) return false;
            if (held.ExpiresAt.HasValue && incoming.ExpiresAt.HasValue && incoming.ExpiresAt.Value < held.ExpiresAt.Value) return false;

            if (ScopeRank(incoming.MaxCompanies) < ScopeRank(held.MaxCompanies)) return false;

            var have = new HashSet<string>(incoming.Modules ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (string module in held.Modules ?? Array.Empty<string>())
            {
                if (!have.Contains(module)) return false;
            }

            return true;
        }

        // 0 = multi-company (no limit), null = mono (1 company), n = n companies.
        private static long ScopeRank(int? maxCompanies)
        {
            if (!maxCompanies.HasValue) return 1;
            if (maxCompanies.Value <= 0) return long.MaxValue;
            return maxCompanies.Value;
        }

        private LicenseResult PersistAndBuild(string token, string context, bool quiet)
        {
            if (string.IsNullOrWhiteSpace(token) || !_verifier.TryVerify(token, out SignedLicensePayload payload))
            {
                _logger.Warn("Signed license failed verification during " + context + "; nothing changes.");
                return quiet
                    ? LicenseResult.Create(LicenseResultKind.Offline, string.Empty, Current)
                    : LicenseResult.Create(LicenseResultKind.Error, "Réponse de licence invalide.", Current);
            }

            if (!IsForThisApp(payload))
            {
                _logger.Warn("Signed license did not match this product/device during " + context + "; nothing changes.");
                return quiet
                    ? LicenseResult.Create(LicenseResultKind.Offline, string.Empty, Current)
                    : LicenseResult.Create(LicenseResultKind.Error, "Licence non conforme à cet appareil.", Current);
            }

            SignedLicensePayload held;
            bool heldUsable;
            lock (_gate)
            {
                held = _currentPayload;
                heldUsable = _current != null && _current.IsUsable;
            }

            if (!MayReplace(payload, held, heldUsable))
            {
                _logger.Info("License " + context + ": the signed answer grants less than this PC already holds; it is ignored and nothing changes.");
                return LicenseResult.Ok(Current);
            }

            if (heldUsable && IsSignedStop(payload, held))
            {
                _logger.Warn("License " + context + ": a correctly signed stop (" + payload.Status + ") for this key and this PC was received.");
            }

            lock (_gate)
            {
                _memoryToken = token;
            }

            Persist(token, payload);
            LicenseSnapshot snapshot = Refresh();

            if (snapshot.IsUsable)
            {
                return LicenseResult.Ok(snapshot);
            }

            // A signed stop (suspended / revoked) or a dated licence past its end.
            return LicenseResult.Create(KindForState(snapshot.State), MessageForState(snapshot.State), snapshot);
        }

        /// <summary>Writes the accepted licence to the database AND the grant file. Never throws.</summary>
        private void Persist(string token, SignedLicensePayload payload)
        {
            try
            {
                StoredLicense existing = null;
                try { existing = _store.Load(); } catch { }
                DateTime now = _utcNow();
                DateTime lastSeen = MaxUtc(ParseIso(existing != null ? existing.LastSeenUtc : null), now);

                var stored = new StoredLicense
                {
                    ProductKey = payload.Product,
                    // Sensitive fields are encrypted at rest (DPAPI); non-secret metadata
                    // is left readable for quick display (it is also inside the signed token).
                    LicenseKey = _cipher.Protect(payload.LicenseKey) ?? payload.LicenseKey,
                    CompanyName = payload.CompanyName,
                    Email = payload.Email,
                    DeviceId = payload.DeviceId,
                    Status = payload.Status,
                    SignedToken = _cipher.Protect(token) ?? token,
                    ActivatedAtUtc = existing != null && !string.IsNullOrEmpty(existing.ActivatedAtUtc)
                        ? existing.ActivatedAtUtc
                        : ToIso(now),
                    LastValidationUtc = ToIso(now),
                    ExpiresAtUtc = ToIso(payload.ExpiresAt),
                    GraceUntilUtc = ToIso(payload.GraceUntil),
                    LastSeenUtc = ToIso(lastSeen)
                };

                _store.Save(stored, payload.Modules ?? Array.Empty<string>());
            }
            catch (Exception ex)
            {
                _logger.Warn("The licence could not be saved in the database (the grant file and this session keep it): " + ex.Message);
            }

            SafeGrantWrite(token, payload.DeviceId);
        }

        private LicenseSnapshot BuildFromStore()
        {
            // 1. The database copy (three tries: a busy or briefly locked database is not « no licence »).
            StoredLicense stored = null;
            bool readFailed = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    stored = LoadDecrypted();
                    readFailed = false;
                    break;
                }
                catch (Exception ex)
                {
                    readFailed = true;
                    if (attempt == 2) _logger.Error("Could not read the local license.", ex);
                    else Thread.Sleep(40 * (attempt + 1));
                }
            }

            // 2. Every signed licence this PC holds: the database, the grant file, this session's last accepted.
            var candidates = new List<KeyValuePair<string, SignedLicensePayload>>();
            AddCandidate(candidates, stored != null ? stored.SignedToken : null);
            LicenseGrantRecord grant = SafeGrantRead();
            AddCandidate(candidates, grant != null ? grant.Token : null);
            string memory;
            lock (_gate) { memory = _memoryToken; }
            AddCandidate(candidates, memory);

            if (candidates.Count == 0)
            {
                if (readFailed)
                {
                    // Nothing readable right now: keep what this session already holds rather than drop it.
                    LicenseSnapshot previous;
                    lock (_gate) { previous = _current; }
                    if (previous != null && previous.IsActivated) return previous;
                    return LicenseSnapshot.NotActivated();
                }

                if (stored == null || string.IsNullOrWhiteSpace(stored.LicenseKey) ||
                    string.IsNullOrWhiteSpace(stored.SignedToken))
                {
                    return LicenseSnapshot.NotActivated();
                }

                _logger.Warn("Stored license is invalid for this machine/product.");
                return InvalidSnapshot(stored);
            }

            // 3. The newest signed licence wins (an old database backup cannot take back a later grant;
            //    a signed stop, being newer, wins over the grant it stops).
            KeyValuePair<string, SignedLicensePayload> chosen = candidates[0];
            foreach (KeyValuePair<string, SignedLicensePayload> c in candidates)
            {
                if (Issued(c.Value) > Issued(chosen.Value)) chosen = c;
            }
            string token = chosen.Key;
            SignedLicensePayload payload = chosen.Value;

            // 4. Heal the copies quietly (never throws): the database and the grant file both hold it.
            bool dbHasIt = stored != null && stored.SignedToken == token;
            if (!dbHasIt && !readFailed)
            {
                try
                {
                    var restored = new StoredLicense
                    {
                        ProductKey = payload.Product,
                        LicenseKey = _cipher.Protect(payload.LicenseKey) ?? payload.LicenseKey,
                        CompanyName = payload.CompanyName,
                        Email = payload.Email,
                        DeviceId = payload.DeviceId,
                        Status = payload.Status,
                        SignedToken = _cipher.Protect(token) ?? token,
                        ActivatedAtUtc = stored != null && !string.IsNullOrEmpty(stored.ActivatedAtUtc) ? stored.ActivatedAtUtc : ToIso(_utcNow()),
                        LastValidationUtc = stored != null ? stored.LastValidationUtc : null,
                        ExpiresAtUtc = ToIso(payload.ExpiresAt),
                        GraceUntilUtc = ToIso(payload.GraceUntil),
                        LastSeenUtc = stored != null ? stored.LastSeenUtc : null
                    };
                    _store.Save(restored, payload.Modules ?? Array.Empty<string>());
                    _logger.Info("The licence was restored in the database from its other copy.");
                }
                catch (Exception ex)
                {
                    _logger.Info("Licence database copy not restored: " + ex.Message);
                }
            }

            if (grant == null || grant.Token != token || grant.DeviceId != payload.DeviceId)
            {
                SafeGrantWrite(token, payload.DeviceId);
            }

            // Anti clock-rollback (dated licences only — a licence with no end date has nothing to roll back to):
            // the effective time never goes backwards from the highest value ever observed, including the
            // server's own clock (the token's issuedAt).
            DateTime now = _utcNow();
            DateTime effectiveNow = MaxUtc(ParseIso(stored != null ? stored.LastSeenUtc : null), now);
            if (payload.IssuedAt.HasValue)
            {
                effectiveNow = MaxUtc(payload.IssuedAt.Value.ToUniversalTime(), effectiveNow);
            }
            try
            {
                _store.UpdateLastSeen(ToIso(effectiveNow));
            }
            catch (Exception ex)
            {
                _logger.Warn("Could not persist last-seen time: " + ex.Message);
            }

            LicenseStateKind state = ComputeState(payload, effectiveNow);

            lock (_gate)
            {
                _currentPayload = payload;
            }

            return new LicenseSnapshot(
                state,
                payload.Product,
                payload.LicenseKey,
                payload.CompanyName,
                payload.Email,
                payload.DeviceId,
                payload.Status,
                payload.Modules,
                ParseIso(stored != null ? stored.ActivatedAtUtc : null),
                ParseIso(stored != null ? stored.LastValidationUtc : null),
                payload.ExpiresAt,
                payload.GraceUntil,
                LicenseTypes.Parse(payload.Type),
                payload.CustomerName,
                payload.MaxCompanies);
        }

        private void AddCandidate(List<KeyValuePair<string, SignedLicensePayload>> list, string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return;
            foreach (KeyValuePair<string, SignedLicensePayload> existing in list)
            {
                if (existing.Key == token) return;
            }
            try
            {
                if (_verifier.TryVerify(token, out SignedLicensePayload payload) && IsForThisApp(payload))
                {
                    list.Add(new KeyValuePair<string, SignedLicensePayload>(token, payload));
                }
            }
            catch (Exception ex)
            {
                _logger.Info("A licence copy could not be checked: " + ex.Message);
            }
        }

        private static DateTime Issued(SignedLicensePayload payload)
        {
            return payload.IssuedAt.HasValue ? payload.IssuedAt.Value.ToUniversalTime() : DateTime.MinValue;
        }

        /// <summary>
        /// The PC identifier the licence was granted to. Normally the computed one. When the computed one
        /// changed since (the PC was renamed, a part was replaced, Windows' hardware query failed), the
        /// grant file sealed on THIS Windows installation still names the identifier it was granted to —
        /// and since that seal cannot be opened on another PC, keeping it cannot move a licence elsewhere.
        /// </summary>
        private string ResolveBoundDeviceId(string computed)
        {
            LicenseGrantRecord grant = SafeGrantRead();
            if (grant == null || string.IsNullOrWhiteSpace(grant.DeviceId) || grant.DeviceId == computed)
            {
                return computed;
            }

            try
            {
                if (_verifier.TryVerify(grant.Token, out SignedLicensePayload payload)
                    && string.Equals(payload.Product, _options.ProductKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(payload.DeviceId, grant.DeviceId, StringComparison.Ordinal))
                {
                    _logger.Info("This PC's identifier changed since activation (rename / hardware); the licence keeps the identifier it was granted to.");
                    return grant.DeviceId;
                }
            }
            catch (Exception ex)
            {
                _logger.Info("Grant identifier not checked: " + ex.Message);
            }

            return computed;
        }

        private LicenseGrantRecord SafeGrantRead()
        {
            if (_grant == null) return null;
            try { return _grant.Read(); }
            catch (Exception ex) { _logger.Info("Licence grant not read: " + ex.Message); return null; }
        }

        private void SafeGrantWrite(string token, string deviceId)
        {
            if (_grant == null) return;
            try { _grant.Write(new LicenseGrantRecord { Token = token, DeviceId = deviceId }); }
            catch (Exception ex) { _logger.Info("Licence grant not written: " + ex.Message); }
        }

        private static LicenseStateKind ComputeState(SignedLicensePayload payload, DateTime now)
        {
            string status = (payload.Status ?? string.Empty).Trim().ToLowerInvariant();

            if (status == "suspended")
            {
                return LicenseStateKind.Suspended;
            }

            if (status == "revoked")
            {
                return LicenseStateKind.Revoked;
            }

            if (status != "active")
            {
                return LicenseStateKind.Invalid;
            }

            if (payload.ExpiresAt.HasValue && now > payload.ExpiresAt.Value)
            {
                return LicenseStateKind.Expired;
            }

            // NO licence ever locks because the poste stayed offline: there is no offline deadline.
            // A lifetime licence never stops; a dated (annual) licence stops at its END DATE above and
            // nowhere else — even with a token from an older server that still carries a graceUntil
            // (it is ignored). Trials live in TrialService and are untouched.
            // LifetimeNeverLocksTests fails if an offline deadline is ever put back.
            return LicenseStateKind.Active;
        }

        private bool IsForThisApp(SignedLicensePayload payload)
        {
            return payload != null
                && string.Equals(payload.Product, _options.ProductKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(payload.DeviceId, DeviceId, StringComparison.Ordinal);
        }


        private LicenseSnapshot InvalidSnapshot(StoredLicense stored)
        {
            return new LicenseSnapshot(
                LicenseStateKind.Invalid,
                _options.ProductKey,
                stored.LicenseKey,
                stored.CompanyName,
                stored.Email,
                _deviceId,
                stored.Status,
                null, null, null, null, null);
        }

        private void SetCurrent(LicenseSnapshot snapshot)
        {
            lock (_gate)
            {
                _current = snapshot;
            }

            EventHandler handler = Changed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private string SafeDeviceId()
        {
            try
            {
                return _deviceIdentity.GetDeviceId();
            }
            catch (Exception ex)
            {
                _logger.Error("Could not compute the device id.", ex);
                return "UNKNOWN-DEVICE";
            }
        }

        private static LicenseResult MapError(BackendLicenseResponse response)
        {
            string code = (response.ErrorCode ?? string.Empty).Trim().ToLowerInvariant();
            LicenseResultKind kind;
            string message;

            switch (code)
            {
                case "invalid_key":
                    kind = LicenseResultKind.InvalidKey;
                    message = "Clé de licence invalide.";
                    break;
                case "device_in_use":
                    kind = LicenseResultKind.DeviceInUse;
                    message = "Licence déjà activée sur un autre appareil.";
                    break;
                case "device_mismatch":
                    kind = LicenseResultKind.DeviceMismatch;
                    message = "Licence liée à un autre appareil.";
                    break;
                case "suspended":
                    kind = LicenseResultKind.Suspended;
                    message = "Licence suspendue. Contactez le fournisseur.";
                    break;
                case "revoked":
                    kind = LicenseResultKind.Revoked;
                    message = "Licence révoquée. Contactez le fournisseur.";
                    break;
                case "wrong_product":
                    kind = LicenseResultKind.WrongProduct;
                    message = "Cette clé n'appartient pas à ce logiciel.";
                    break;
                case "unknown_product":
                    kind = LicenseResultKind.UnknownProduct;
                    message = "Produit non reconnu par le serveur.";
                    break;
                case "key_invalid":
                    kind = LicenseResultKind.KeyInvalid;
                    message = "Clé d'activation invalide.";
                    break;
                case "key_used":
                    kind = LicenseResultKind.KeyUsed;
                    message = "Cette clé d'activation a déjà été utilisée.";
                    break;
                case "key_revoked":
                    kind = LicenseResultKind.KeyRevoked;
                    message = "Cette clé d'activation a été révoquée.";
                    break;
                case "key_expired":
                    kind = LicenseResultKind.KeyExpired;
                    message = "Cette clé d'activation a expiré.";
                    break;
                case "key_wrong_license":
                    kind = LicenseResultKind.KeyWrongLicense;
                    message = "Cette clé n'appartient pas à votre licence.";
                    break;
                case "module_already_active":
                    kind = LicenseResultKind.ModuleAlreadyActive;
                    message = "Ce module est déjà activé.";
                    break;
                default:
                    kind = LicenseResultKind.Error;
                    message = string.IsNullOrWhiteSpace(response.ErrorMessage)
                        ? "Une erreur est survenue lors de la vérification de la licence."
                        : response.ErrorMessage;
                    break;
            }

            return LicenseResult.Create(kind, message, null);
        }

        private static LicenseResultKind KindForState(LicenseStateKind state)
        {
            switch (state)
            {
                case LicenseStateKind.Suspended: return LicenseResultKind.Suspended;
                case LicenseStateKind.Revoked: return LicenseResultKind.Revoked;
                default: return LicenseResultKind.Error;
            }
        }

        private static string MessageForState(LicenseStateKind state)
        {
            switch (state)
            {
                case LicenseStateKind.Suspended: return "Licence suspendue. Contactez le fournisseur.";
                case LicenseStateKind.Revoked: return "Licence révoquée. Contactez le fournisseur.";
                case LicenseStateKind.Expired: return "Licence expirée.";
                case LicenseStateKind.GraceExpired: return "Veuillez vous connecter à Internet pour valider la licence.";
                default: return "Licence non utilisable.";
            }
        }

        private static string Normalize(string key)
        {
            return (key ?? string.Empty).Trim().ToUpperInvariant();
        }

        private static DateTime MaxUtc(DateTime? a, DateTime b)
        {
            return a.HasValue && a.Value > b ? a.Value : b;
        }

        private static string ToIso(DateTime value)
        {
            return value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }

        private static string ToIso(DateTime? value)
        {
            return value.HasValue ? ToIso(value.Value) : null;
        }

        private static DateTime? ParseIso(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            // ISO-8601 "o" values are written in UTC (trailing Z); RoundtripKind parses
            // them back as UTC. (RoundtripKind must not be combined with AdjustToUniversal.)
            if (DateTime.TryParse(value, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out DateTime parsed))
            {
                return parsed.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
                    : parsed.ToUniversalTime();
            }

            return null;
        }
    }
}
