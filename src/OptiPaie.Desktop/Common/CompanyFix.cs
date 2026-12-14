using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.ViewModels;

namespace OptiPaie.Desktop.Common
{
    /// <summary>
    /// 1.64.0: « N° employeur CNAS manquant » → one click opens the company form with the cursor in that field.
    /// Used by the CNAS screen and the dashboard's « À traiter » line.
    /// </summary>
    public static class CompanyFix
    {
        public const string CnasEmployerField = "CnasEmployerNumber";

        /// <summary>May this user fill the company's details (the same rule as the Entreprises screen)?</summary>
        public static bool CanFix(AppServices services) => ScreenAccess.CanEdit(services, "companies");

        /// <summary>Opens the company form on the CNAS employer number. True when the user saved it.</summary>
        public static bool OpenOnCnasEmployerNumber(AppServices services, long companyId)
        {
            Company full = services.Companies.Get(companyId);
            if (full == null) return false;
            var vm = new CompanyEditViewModel(services, full, false) { FocusField = CnasEmployerField };
            bool saved = Dialogs.ShowCompanyEditor(vm);
            if (saved) services.CompanyContext.Reload();
            return saved;
        }
    }
}
