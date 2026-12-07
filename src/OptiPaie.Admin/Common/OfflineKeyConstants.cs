namespace OptiPaie.Admin.Common
{
    /// <summary>
    /// The PUBLIC half of the owner's offline key — the half that can only CHECK a code, never make one.
    /// The same value is built into the desktop program (OptiPaie.Desktop/Composition/LicensingConfig.cs).
    /// The private half is never in the repository, the docs or any message: it lives sealed on the owner's
    /// PC and in the owner's passphrase-locked backups only.
    /// </summary>
    public static class OfflineKeyConstants
    {
        public const string PublicKeyHex = "43d74c044a185a18f687181151236e0b85750fda30db5d46bd305dd661e37eb1";
    }
}
