using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Security;

namespace OptiPaie.Desktop.Composition
{
    /// <summary>
    /// Bridges the signed-in <see cref="UserSession"/> to the service-layer <see cref="IAccessContext"/>.
    /// Evaluated lazily at each call so it reflects the session as it is at that moment. Enforcement
    /// is active only while the login gate is on AND a user exists (same rule as the UI gate); the
    /// owner session (no local user) and an open install both resolve to full administrator access.
    /// Created early (before the session exists) and <see cref="Bind"/>-ed once both do, so the
    /// service graph can be wired without reordering.
    /// </summary>
    public sealed class SessionAccessContext : IAccessContext
    {
        private UserSession _session;
        private IUserService _users;
        private ICustomerAccountService _owner;

        public void Bind(UserSession session, IUserService users, ICustomerAccountService owner)
        {
            _session = session;
            _users = users;
            _owner = owner;
            _enforcedKnown = false;
        }

        /// <summary>1.54.0: on an online user's PC the permissions always apply (there is no login switch there).</summary>
        public bool Always { get; set; }

        /// <summary>1.73.0 SPEED: read at most once a second. Screens ask this for EVERY row they show (300 database reads
        /// to open « Contrats » with 300 employees on 1.72.0); the answer only changes when an administrator switches the
        /// sign-in on or off or adds the first user, and a second's delay there changes nothing for anyone.
        /// <see cref="Refresh"/> forgets it at once (the users screen calls it after a change).</summary>
        public bool IsEnforced
        {
            get
            {
                if (Always) return true;
                if (_users == null) return false;
                int now = System.Environment.TickCount;
                if (_enforcedKnown && unchecked(now - _enforcedAt) >= 0 && unchecked(now - _enforcedAt) < 1000) return _enforced;
                bool value = _users.IsLoginRequired();
                _enforced = value;
                _enforcedAt = now;
                _enforcedKnown = true;
                return value;
            }
        }

        private volatile bool _enforced, _enforcedKnown;
        private int _enforcedAt;

        /// <summary>Forgets the remembered sign-in answer (after the sign-in switch or the users change).</summary>
        public void Refresh() => _enforcedKnown = false;

        public UserRole CurrentRole =>
            _session != null && _session.Current != null ? _session.Current.Role : UserRole.Admin;

        // The owner is the signed-in customer account (no local user seated). An administrator USER
        // is not the owner.
        public bool IsOwner =>
            (_session == null || _session.Current == null) && _owner != null && _owner.IsSignedIn;

        public long? CurrentUserId =>
            _session != null && _session.Current != null ? _session.Current.Id : (long?)null;
    }
}
