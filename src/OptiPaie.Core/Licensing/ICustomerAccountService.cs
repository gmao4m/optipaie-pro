namespace OptiPaie.Core.Licensing
{
    /// <summary>
    /// The single, local customer account that drives login/logout on THIS machine —
    /// created once at first activation (email + company + password) and then verified
    /// entirely offline. It is deliberately independent of both the license (which gates
    /// whether the app may run at all) and the optional multi-user login feature.
    /// <para>
    /// The password is stored only as a salted PBKDF2 hash (never in clear), wrapped with
    /// DPAPI so a copied database cannot be brute-forced on another machine. Because it is
    /// fully local, sign-in after a logout works with no Internet and never re-asks for a
    /// license key.
    /// </para>
    /// </summary>
    public interface ICustomerAccountService
    {
        /// <summary>True once an account has been created on this installation.</summary>
        bool HasAccount { get; }

        /// <summary>True while a session is active (the user has not signed out).</summary>
        bool IsSignedIn { get; }

        /// <summary>The account email (also stamped on the license), or empty.</summary>
        string Email { get; }

        /// <summary>The company name entered at sign-up, or empty.</summary>
        string Company { get; }

        /// <summary>
        /// Creates (or replaces) the local account and opens a session immediately.
        /// Called after a license is successfully activated.
        /// </summary>
        void Register(string email, string company, string password);

        /// <summary>
        /// Verifies email + password against the stored account and, on success, opens a
        /// session. Returns false on any mismatch. Fully offline.
        /// </summary>
        bool SignIn(string email, string password);

        /// <summary>Ends the session but keeps the account (and the license) intact.</summary>
        void SignOut();

        /// <summary>Removes the account entirely (rarely needed).</summary>
        void Clear();

        /// <summary>True once a one-time recovery code has been issued for the account.</summary>
        bool HasRecoveryCode { get; }

        /// <summary>
        /// Generates a NEW one-time recovery code, stores only its hash, and returns the plaintext to
        /// show ONCE (print/copy). Any previous code is replaced. Returns null when there is no
        /// account. Fully offline, no network.
        /// </summary>
        string IssueRecoveryCode();

        /// <summary>
        /// Recovers the account with the one-time code: on the correct code it sets a new password,
        /// CONSUMES the code and issues a fresh one (returned in the result). Rate-limited against
        /// guessing; every attempt (success or failure) is audited. Fully offline, no network.
        /// </summary>
        RecoveryResult RecoverWithCode(string code, string newPassword);

        /// <summary>
        /// 1.62.0 — the owner forgot his password AND has no recovery code: the licence key already kept on this PC
        /// proves he is the buyer. Checked here only (no Internet, nothing re-activated, nothing asked of the server),
        /// with the same attempt limit as the recovery code. On success the new password is set and he is signed in.
        /// </summary>
        RecoveryResult RecoverWithLicenceKey(string typedKey, string keptKey, string newPassword);
    }
}
