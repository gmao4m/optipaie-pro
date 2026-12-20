using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;

namespace OptiPaie.Desktop.Common
{
    /// <summary>
    /// 1.67.0: the two actions on an employee, side by side wherever he is shown. Neither replaces the other.
    /// « Fin de contrat » = a real employee who left: departure date, history kept, end-of-service paper (the same
    /// windows as in Contrats). « Supprimer définitivement » = someone entered by mistake or to try: all of it is erased.
    /// </summary>
    public static class EmployeeActions
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static string L(string key) => TranslationSource.Instance[key];

        // ------------------------------------------------------------------ Fin de contrat

        /// <summary>True when something changed (the contract was ended, or his form was saved).</summary>
        public static bool EndContract(AppServices services, long employeeId)
        {
            Employee employee = services.Employees.Get(employeeId);
            if (employee == null) return false;
            string name = NameOf(employee);
            ContractSummary active = services.Contracts.GetByEmployee(employeeId).FirstOrDefault(c => c.Status == ContractStatus.Active);
            if (active != null)
                return Terminate(services, active.ContractId, employeeId, name, r =>
                {
                    if (r.IsFailure) Dialogs.Error(ResultText.Localize(services.Localization, r.Error, r.ErrorCode));
                    return r.IsSuccess;
                });

            if (employee.ExitDate.HasValue)
            {
                Dialogs.Info(string.Format(Fr, L("Emp_EndAlready"), name, employee.ExitDate.Value.ToString("dd/MM/yyyy", Fr)));
                return false;
            }

            // Nothing to end: the departure date is on his form.
            Dialogs.Info(string.Format(Fr, L("Emp_EndNoContract"), name));
            return Dialogs.ShowEmployeeEditor(new EmployeeEditViewModel(services, employee, false));
        }

        /// <summary>The end of a contract, exactly as « Contrats » has always done it (moved here, shared by both).</summary>
        public static bool Terminate(AppServices services, long contractId, long employeeId, string employeeName, Func<Result, bool> run)
        {
            EmploymentContract full = services.Contracts.Get(contractId);
            // 1.53.0: what he still holds is listed in the dialog, with its value, BEFORE the exit is confirmed.
            var heldBefore = services.Assets.GetHeldByEmployee(employeeId);
            var vm = new ContractTerminateViewModel(full?.NoticeDays, heldBefore);
            var window = new ContractTerminateWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;

            if (window.ShowDialog() != true) return false;

            bool terminated = run(services.Contracts.Terminate(contractId, vm.EffectiveDate, vm.Reason, vm.NoticeDaysValue));
            if (!terminated) return false; // a failed termination must NOT pop the exit-clearance box

            // 0048: a leaver with loans or advances still owed - offer the end-of-service paper now,
            // which closes them (taken from the end-of-service amount, any rest named as owed).
            // 1.53.0: also when he still holds equipment (already listed in the exit dialog): the paper
            // lists it, and deducting it is ticked there, item by item.
            decimal owed = services.Loans.GetOutstanding(employeeId);
            bool holds = vm.HasHeld;
            string ask = owed > 0m
                ? string.Format(Fr, L("Contract_ExitLoansConfirm"), employeeName, owed.ToString("N2", Fr))
                : string.Format(Fr, L("Contract_ExitEquipmentConfirm"), employeeName, vm.HeldItems.Count, vm.HeldTotal.ToString("N2", Fr));
            if ((owed > 0m || holds) && Dialogs.Confirm(ask))
            {
                OptiPaie.Desktop.Documents.ExitSettlementPrinter.Print(services, employeeId,
                    services.CompanyContext.Active != null ? services.CompanyContext.Active.NameFr : string.Empty);
            }
            return true;
        }

        // ------------------------------------------------------------------ Supprimer définitivement

        /// <summary>One sentence, one answer, and he is erased with everything he had. Null when nothing was erased; else what to say afterwards.</summary>
        public static string Delete(AppServices services, IReadOnlyCollection<long> ids)
        {
            bool online = OptiPaie.Core.Online.SectionGuard.OnlineCopy;
            List<EmployeeOwned> owned = ids.Select(id => services.Employees.GetOwned(id)).Where(o => o != null).ToList();
            if (owned.Count == 0) return null;
            if (!Dialogs.AskDanger(Sentence(owned, online), L("Emp_DeleteForGood"), L("Common_Cancel"))) return null;

            Result result = services.Employees.Delete(ids);
            if (result.IsFailure) { Dialogs.Error(result.Error); return null; }
            return (owned.Count == 1 ? string.Format(Fr, L("Emp_Deleted_One"), owned[0].Name) : string.Format(Fr, L("Emp_Deleted_Many"), owned.Count))
                   + " " + L(online ? "Emp_Deleted_BinOnline" : owned.Count == 1 ? "Emp_Deleted_Bin" : "Emp_Deleted_BinMany");
        }

        /// <summary>« Supprimer BENALI Karim définitivement ? — 1 contrat · 3 bulletins · 42 jours de pointage · 1 avance. — Tout sera effacé. »</summary>
        public static string Sentence(IReadOnlyList<EmployeeOwned> owned, bool online = false)
        {
            var lines = new List<string>
            {
                owned.Count == 1 ? string.Format(Fr, L("Emp_DeleteAsk_One"), owned[0].Name) : string.Format(Fr, L("Emp_DeleteAsk_Many"), owned.Count)
            };
            if (owned.Count > 1) lines.Add(string.Join(L("Common_ListSeparator"), owned.Select(o => o.Name)) + ".");
            string counts = Counts(owned);
            if (counts.Length > 0) lines.Add(counts + ".");
            lines.Add(L("Emp_DeleteAsk_All"));

            List<DateTime> paid = owned.SelectMany(o => o.PaidMonths).Distinct().OrderBy(m => m).ToList();
            if (paid.Count > 0)
            {
                lines.Add(string.Empty);
                lines.Add(string.Format(Fr, L(paid.Count == 1 ? "Emp_DeleteAsk_Paid_One" : "Emp_DeleteAsk_Paid_Many"), Months(paid)));
            }
            if (online) { lines.Add(string.Empty); lines.Add(L("Emp_DeleteAsk_Online")); }
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>What he has, without the zeros: « 1 contrat · 3 bulletins · 42 jours de pointage · 1 avance ».</summary>
        public static string Counts(IReadOnlyList<EmployeeOwned> owned)
        {
            var parts = new List<string>();
            void Add(string key, Func<EmployeeOwned, int> of) { int n = owned.Sum(of); if (n > 0) parts.Add(Plural(L(key), n)); }
            Add("Emp_N_Contracts", o => o.Contracts);
            Add("Emp_N_Payslips", o => o.Payslips);
            Add("Emp_N_Days", o => o.AttendanceDays);
            Add("Emp_N_Leaves", o => o.LeaveRequests);
            Add("Emp_N_Advances", o => o.Advances);
            Add("Emp_N_Loans", o => o.Loans - o.Advances);
            Add("Emp_N_Certificates", o => o.Certificates);
            Add("Emp_N_Assets", o => o.Assets);
            Add("Emp_N_Evaluations", o => o.Evaluations);
            Add("Emp_N_Trainings", o => o.Trainings);
            return string.Join(" · ", parts);
        }

        /// <summary>French « one|many »; Arabic « one|two|3 to 10|11 and more ».</summary>
        public static string Plural(string forms, int n)
        {
            string[] f = forms.Split('|');
            int i = n == 1 ? 0 : f.Length == 2 ? 1 : n == 2 ? 1 : n % 100 >= 3 && n % 100 <= 10 ? 2 : 3;
            return string.Format(Fr, f[Math.Min(i, f.Length - 1)], n);
        }

        /// <summary>« novembre 2026 », « octobre 2026, novembre 2026 », or « 12 mois, de décembre 2025 à novembre 2026 ».</summary>
        private static string Months(IReadOnlyList<DateTime> months)
        {
            string Name(DateTime m) => UiMonths.Name(m.Month, Fr.DateTimeFormat.GetMonthName(m.Month)) + " " + m.Year.ToString(Fr);
            return months.Count <= 3 ? string.Join(L("Common_ListSeparator"), months.Select(Name))
                : string.Format(Fr, L("Emp_MonthsRange"), months.Count, Name(months[0]), Name(months[months.Count - 1]));
        }

        public static string NameOf(Employee e) => (e.LastNameFr + " " + e.FirstNameFr).Trim();
    }
}
