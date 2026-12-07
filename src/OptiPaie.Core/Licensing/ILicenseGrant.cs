namespace OptiPaie.Core.Licensing
{
    /// <summary>
    /// 1.56.0 — a second, independent copy of the licence this PC was GRANTED, kept outside the
    /// database. It holds the signed token (it proves itself: nobody can forge it) and the device id
    /// the licence was bound to on THIS Windows installation. It is what keeps a granted licence
    /// working when the database copy cannot be read, when the Windows user's protection keys are
    /// lost, or when the PC is renamed. Every method must swallow its own errors: a grant that
    /// cannot be read or written is simply "no extra information", never "no licence".
    /// </summary>
    public interface ILicenseGrant
    {
        /// <summary>The saved grant, or null when there is none or it cannot be read on this installation.</summary>
        LicenseGrantRecord Read();

        /// <summary>Saves the grant. Returns false (never throws) when it cannot be written.</summary>
        bool Write(LicenseGrantRecord record);

        /// <summary>Removes every copy — ONLY for the customer's own « Désactiver » button. Never throws.</summary>
        void Clear();
    }

    public sealed class LicenseGrantRecord
    {
        /// <summary>The signed licence token, exactly as the server or the owner's offline tool signed it.</summary>
        public string Token { get; set; }

        /// <summary>The device id the token is bound to, sealed on this Windows installation.</summary>
        public string DeviceId { get; set; }
    }
}
