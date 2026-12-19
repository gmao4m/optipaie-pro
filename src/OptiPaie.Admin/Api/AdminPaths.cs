using System;
using System.Configuration;
using System.IO;

namespace OptiPaie.Admin.Api
{
    /// <summary>
    /// Where this console keeps its few local files (the saved sign-in, the last values of « Nouvelle clé en ligne »):
    /// %LocalAppData%\OptiPaie PRO Admin, outside the install folder, so an update never signs the owner out.
    /// « Admin.DataDirectory » in the .config names another folder: a test copy then never touches the owner's files.
    /// </summary>
    public static class AdminPaths
    {
        public static string Local
        {
            get
            {
                string dir = ConfigurationManager.AppSettings["Admin.DataDirectory"];
                if (string.IsNullOrWhiteSpace(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiPaie PRO Admin");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
    }
}
