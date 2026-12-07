using System;
using System.IO;

namespace OptiPaie.Admin.Common
{
    /// <summary>
    /// 1.56.0 — the offline code tool without its window (no server, no sign-in):
    /// <code>
    ///   "OptiPaie PRO Admin.exe" --offline-create-key  OUT_PUBLIC.txt
    ///   "OptiPaie PRO Admin.exe" --offline-code  DEVICE_ID  "COMPANY"  mono|multi  lifetime|months:N  OUT_CODE.txt
    /// </code>
    /// Only public things are ever written out: the public half of the key, or an activation code.
    /// Exit codes: 0 done, 2 refused (message in OUT + ".error.txt").
    /// </summary>
    public static class OfflineCommandLine
    {
        public static int Run(string[] args)
        {
            string output = args.Length > 1 ? args[args.Length - 1] : null;
            try
            {
                switch (args[0])
                {
                    case "--offline-create-key":
                        File.WriteAllText(output, OfflineCodes.CreateKey());
                        return 0;
                    case "--offline-code":
                        if (args.Length != 6) throw new ArgumentException("--offline-code DEVICE \"COMPANY\" mono|multi lifetime|months:N OUT");
                        bool multi = string.Equals(args[3], "multi", StringComparison.OrdinalIgnoreCase);
                        int? months = args[4].StartsWith("months:", StringComparison.OrdinalIgnoreCase) ? int.Parse(args[4].Substring(7)) : (int?)null;
                        File.WriteAllText(output, OfflineCodes.MakeCode(args[1], args[2], null, multi, months));
                        return 0;
                    default:
                        throw new ArgumentException("Unknown option " + args[0]);
                }
            }
            catch (Exception ex)
            {
                try { if (output != null) File.WriteAllText(output + ".error.txt", ex.Message); } catch { }
                return 2;
            }
        }
    }
}
