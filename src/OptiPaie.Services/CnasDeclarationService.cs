using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Services.Cnas;

namespace OptiPaie.Services
{
    /// <summary>
    /// CNAS declarations (DAC/DAS) — READ ONLY. Reads persisted payslips (through the archive)
    /// and employee/company identity to report declaration readiness. It never calls the
    /// payroll engine, never writes, and is always scoped to one explicit company.
    /// </summary>
    public sealed class CnasDeclarationService : ICnasDeclarationService
    {
        // Identity validation (NSS, birth date, employer number) lives in CnasIdentityRules —
        // the single source of truth shared with the DAS export controller (étape 8).

        // Fallback used ONLY when a payslip carries no measured WorkedHours: a standard month of
        // ~40 h/week (= 173,33 h) reproduces the 520 H of a full quarter in the reference files.
        // It is an ESTIMATION, never measured — every quarter that uses it is flagged IsEstimated.
        // À CONFIRMER (voir docs/cnas-das-data-gaps.md §1).
        private const decimal EstimatedMonthlyHours = 173.33m;

        // Official CNAS contribution split (décret 94-187 modifié) — DISPLAY ONLY, "à confirmer".
        // These are NOT applied to any payslip and change NO rate; they are shown next to the
        // app's configured rates so the 26 % (config) vs 25,5 % (official patronale) gap can be
        // arbitrated with an accountant. Patronale sums to 0,255 ; salariale to 0,09.
        private static readonly (string Name, decimal Pat, decimal Sal)[] OfficialSplit =
        {
            ("Assurances sociales", 0.115m, 0.015m),
            ("Accidents du travail", 0.0125m, 0m),
            ("Retraite", 0.11m, 0.0675m),
            ("Retraite anticipée", 0.0025m, 0.0025m),
            ("Chômage", 0.01m, 0.005m),
            ("Œuvres sociales", 0.005m, 0m),
        };
        // 1.53.0 - ONE employer rate: the figure compared with the applied one is no longer a second,
        // fixed 25,5 % here; it reads the SAME configurable source as the payslip engine
        // (IConfigurationService.GetCnasEmployerRate = legal parameter CNAS_EMPLOYER_RATE, default 26 %,
        // unchanged). The split above stays a documentary reference « à confirmer » only.
        private const decimal OfficialSalarialeRate = 0.09m;

        private readonly ICompanyService _companies;
        private readonly IEmployeeService _employees;
        private readonly IArchiveService _archive;
        private readonly IConfigurationService _configuration;
        private readonly OptiPaie.Core.Security.IAccessContext _access;

        public CnasDeclarationService(
            ICompanyService companies,
            IEmployeeService employees,
            IArchiveService archive,
            IConfigurationService configuration,
            OptiPaie.Core.Security.IAccessContext access = null)
        {
            _companies = Guard.AgainstNull(companies, nameof(companies));
            _employees = Guard.AgainstNull(employees, nameof(employees));
            _archive = Guard.AgainstNull(archive, nameof(archive));
            _configuration = Guard.AgainstNull(configuration, nameof(configuration));
            _access = access;
        }

        /// <summary>
        /// Guards reading a CNAS declaration: only roles that may VIEW CNAS (administrators, payroll,
        /// accountant) may build one. Gate off / no context ⇒ allowed (legacy behaviour).
        /// </summary>
        private void RequireView()
        {
            if (_access != null && _access.IsEnforced &&
                !OptiPaie.Core.Security.AccessPolicy.CanOpen(_access.CurrentRole, "cnas"))
            {
                throw new OptiPaie.Core.Security.AccessDeniedException(OptiPaie.Core.Security.Permission.ManageCnas);
            }
        }

        /// <summary>
        /// Guards EXPORTING CNAS files — guarded exactly as strictly as viewing them (same role set):
        /// a role that cannot see a declaration may not write its file. Gate off ⇒ allowed.
        /// </summary>
        private void RequireExport()
        {
            if (_access != null && _access.IsEnforced &&
                !OptiPaie.Core.Security.AccessPolicy.CanExportCnas(_access.CurrentRole))
            {
                throw new OptiPaie.Core.Security.AccessDeniedException(OptiPaie.Core.Security.Permission.ManageCnas);
            }
        }

        public CnasReadinessReport CheckReadiness(long companyId, int year)
        {
            RequireView();
            // RISK #1 — a declaration must never read across companies: no default, no null.
            if (companyId <= 0)
            {
                throw new ArgumentException(
                    "Aucune entreprise active : une déclaration CNAS doit être limitée à une entreprise explicite.",
                    nameof(companyId));
            }

            Company company = _companies.Get(companyId);
            if (company == null)
            {
                throw new ArgumentException("Entreprise introuvable.", nameof(companyId));
            }

            string employer = (company.CnasEmployerNumber ?? string.Empty).Trim();
            bool employerMissing = CnasIdentityRules.IsEmployerNumberMissing(company.CnasEmployerNumber);
            bool employerMalformed = CnasIdentityRules.IsEmployerNumberMalformed(company.CnasEmployerNumber);

            decimal snmg = _configuration.GetSnmg();

            // The year's persisted payslips grouped by employee — read only, company-scoped.
            Dictionary<long, List<Payslip>> byEmployee = LoadYearPayslips(companyId, year);

            var rows = new List<CnasEmployeeReadiness>();
            // 1.63.0: an employee « sans contrat » today, with no declared payslip in N, is in no declaration.
            DateTime today = DateTime.Today;
            IReadOnlyDictionary<long, bool> withoutNow = _employees.WithoutContractIn(companyId, today.Year, today.Month);
            foreach (Employee e in _employees.GetByCompany(companyId, true))
            {
                bool hasPayslips = byEmployee.TryGetValue(e.Id, out List<Payslip> slips);

                // Only employees relevant to year N: still active, or paid at least once in N.
                if (!e.IsActive && !hasPayslips)
                {
                    continue;
                }
                if (!hasPayslips && withoutNow.TryGetValue(e.Id, out bool without) && without)
                {
                    continue;
                }

                bool nssMissing = CnasIdentityRules.IsNssMissing(e.Nss);
                bool nssMalformed = CnasIdentityRules.IsNssMalformed(e.Nss);

                int monthsBelow = hasPayslips ? slips.Count(p => p.BaseCotisable < snmg) : 0;
                int payslipMonths = hasPayslips ? slips.Count : 0;

                rows.Add(new CnasEmployeeReadiness(
                    e.Id,
                    (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                    nssMissing,
                    nssMalformed,
                    CnasIdentityRules.IsBirthDateMissing(e.BirthDate),
                    monthsBelow,
                    payslipMonths));
            }

            return new CnasReadinessReport(
                companyId,
                year,
                employer,
                employerMissing,
                employerMalformed,
                rows.OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase).ToList());
        }

        public CnasDacReport BuildDac(long companyId, int year, IReadOnlyList<int> months)
        {
            RequireView();
            // RISK #1 — a declaration must never read across companies: no default, no null.
            if (companyId <= 0)
            {
                throw new ArgumentException(
                    "Aucune entreprise active : une déclaration CNAS doit être limitée à une entreprise explicite.",
                    nameof(companyId));
            }

            Company company = _companies.Get(companyId);
            if (company == null)
            {
                throw new ArgumentException("Entreprise introuvable.", nameof(companyId));
            }

            string employer = (company.CnasEmployerNumber ?? string.Empty).Trim();
            bool employerMissing = CnasIdentityRules.IsEmployerNumberMissing(company.CnasEmployerNumber);
            bool employerMalformed = CnasIdentityRules.IsEmployerNumberMalformed(company.CnasEmployerNumber);

            IReadOnlyList<int> monthSet = months ?? new List<int>();
            List<Payslip> slips = LoadPeriodPayslips(companyId, year, monthSet);

            decimal assiette = slips.Sum(p => p.BaseCotisable);
            decimal frozenEmployee = slips.Sum(p => p.CnasEmployee);
            decimal frozenEmployer = slips.Sum(p => p.CnasEmployer);
            int effectif = slips.Select(p => p.EmployeeId).Distinct().Count();

            // Applied = the app's CONFIGURED rates (LegalParameters). Not modified here.
            decimal rateSalariale = _configuration.GetCnasEmployeeRate();
            decimal ratePatronale = _configuration.GetCnasEmployerRate();

            List<CnasContributionBranch> branches = OfficialSplit
                .Select(b => new CnasContributionBranch(b.Name, b.Pat, b.Sal, assiette))
                .ToList();

            return new CnasDacReport(
                companyId, year, monthSet.OrderBy(m => m).ToList(),
                employer, employerMissing, employerMalformed,
                effectif, assiette, rateSalariale, ratePatronale,
                frozenEmployee, frozenEmployer,
                branches, OfficialSalarialeRate, ratePatronale);
        }

        /// <summary>1.63.0: where employees « sans contrat » appear (Paramètres → Employés sans contrat).</summary>
        public WithoutContractRules Rules { get; set; } = WithoutContractRules.Defaults;

        public IReadOnlyList<CnasMovementRow> BuildMovements(long companyId, int year, IReadOnlyList<int> months)
        {
            RequireView();
            // RISK #1 — a declaration must never read across companies: no default, no null.
            if (companyId <= 0)
            {
                throw new ArgumentException(
                    "Aucune entreprise active : une déclaration CNAS doit être limitée à une entreprise explicite.",
                    nameof(companyId));
            }

            if (_companies.Get(companyId) == null) // consistency with the other entry points
            {
                throw new ArgumentException("Entreprise introuvable.", nameof(companyId));
            }

            HashSet<int> monthSet = (months == null || months.Count == 0) ? null : new HashSet<int>(months);
            bool InPeriod(DateTime d) => d.Year == year && (monthSet == null || monthSet.Contains(d.Month));

            var rows = new List<CnasMovementRow>();
            // 1.63.0: a hire or an exit of an employee « sans contrat » in that month is no CNAS movement.
            // 1.73.0 SPEED: the whole company's contract kinds in one read (was one read per employee), the setting read once
            var kinds = new Dictionary<long, IReadOnlyList<EmployeeContractKind>>();
            foreach (var kv in _employees.GetContractKindsByEmployee(companyId)) kinds[kv.Key] = kv.Value;
            IReadOnlyList<EmployeeContractKind> none = new List<EmployeeContractKind>();
            bool switchIsEntry = (Rules ?? WithoutContractRules.Defaults).SwitchIsCnasEntry;
            bool Without(Employee emp, DateTime d)
            {
                if (!kinds.TryGetValue(emp.Id, out IReadOnlyList<EmployeeContractKind> k))
                {
                    k = none;
                    kinds[emp.Id] = k;
                }
                return EmployeeContractKind.IsWithoutContract(k, d.Year, d.Month);
            }
            // Include inactive employees so an exit that ends the contract still surfaces.
            foreach (Employee e in _employees.GetByCompany(companyId, true))
            {
                string nss = (e.Nss ?? string.Empty).Trim();
                if (InPeriod(e.HireDate) && !Without(e, e.HireDate))
                {
                    rows.Add(new CnasMovementRow(e.Id, nss, e.LastNameFr, e.FirstNameFr, true, e.HireDate));
                }
                if (e.ExitDate.HasValue && InPeriod(e.ExitDate.Value) && !Without(e, e.ExitDate.Value))
                {
                    rows.Add(new CnasMovementRow(e.Id, nss, e.LastNameFr, e.FirstNameFr, false, e.ExitDate.Value));
                }

                // 1.63.0 (owner's decision, a setting): moving from « sans contrat » to « avec contrat » IS a CNAS entry,
                // dated the first day of the month the change applies from.
                if (switchIsEntry)
                {
                    Without(e, e.HireDate); // makes sure he has an entry
                    IReadOnlyList<ContractKindPeriod> periods = EmployeeContractKind.Periods(kinds[e.Id], e.HireDate);
                    for (int i = 1; i < periods.Count; i++)
                    {
                        if (periods[i - 1].WithoutContract && !periods[i].WithoutContract && InPeriod(periods[i].FromMonth)
                            && (!e.ExitDate.HasValue || e.ExitDate.Value.Date >= periods[i].FromMonth))
                        {
                            rows.Add(new CnasMovementRow(e.Id, nss, e.LastNameFr, e.FirstNameFr, true, periods[i].FromMonth));
                        }
                    }
                }
            }

            return rows
                .OrderBy(r => r.Date)
                .ThenBy(r => r.LastName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public CnasDasReport BuildDas(long companyId, int year)
        {
            RequireView();
            // RISK #1 — a declaration must never read across companies: no default, no null.
            if (companyId <= 0)
            {
                throw new ArgumentException(
                    "Aucune entreprise active : une déclaration CNAS doit être limitée à une entreprise explicite.",
                    nameof(companyId));
            }

            Company company = _companies.Get(companyId);
            if (company == null)
            {
                throw new ArgumentException("Entreprise introuvable.", nameof(companyId));
            }

            // The DAS file carries the digits only (« 091-024-5789 » → « 0910245789 »), exactly what the readiness
            // check counted: a number the check accepts can no longer be refused at the last step.
            string employer = CnasIdentityRules.IsEmployerNumberMalformed(company.CnasEmployerNumber)
                ? (company.CnasEmployerNumber ?? string.Empty).Trim()
                : CnasIdentityRules.EmployerNumberForFile(company.CnasEmployerNumber);

            Dictionary<long, Employee> employeesById = _employees.GetByCompany(companyId, true)
                .ToDictionary(e => e.Id);
            Dictionary<long, List<MonthlySlip>> byEmployee = LoadYearByMonth(companyId, year);

            var employees = new List<CnasDasEmployee>();
            var quarterTotals = new decimal[4];
            bool anyEstimated = false;

            foreach (KeyValuePair<long, List<MonthlySlip>> kv in byEmployee)
            {
                if (!employeesById.TryGetValue(kv.Key, out Employee e))
                {
                    // A payslip whose employee is no longer in the company's current list — only
                    // possible from LEGACY data (an employee soft-deleted before deletion-with-
                    // payslips was blocked). Resolve the identity best-effort, but NEVER skip: the
                    // salary is still counted so the DAS population and annual total match the DAC
                    // exactly and the cross-check never breaks (DAC and DAS count the same people).
                    e = _employees.Get(kv.Key) ?? new Employee { Id = kv.Key };
                }

                var salary = new decimal[4];
                var hours = new decimal[4];
                var estimated = new bool[4];
                foreach (MonthlySlip ms in kv.Value)
                {
                    int q = (ms.Month - 1) / 3; // 0..3
                    if (q < 0 || q > 3) continue;
                    salary[q] += ms.Slip.BaseCotisable;
                    if (ms.Slip.WorkedHours > 0m)
                    {
                        hours[q] += ms.Slip.WorkedHours;      // measured
                    }
                    else
                    {
                        hours[q] += EstimatedMonthlyHours;    // estimated — flagged below
                        estimated[q] = true;
                    }
                }

                var quarters = new List<CnasDasQuarter>(4);
                decimal annual = 0m;
                bool employeeEstimated = false;
                for (int q = 0; q < 4; q++)
                {
                    int wholeHours = (int)Math.Round(hours[q], 0, MidpointRounding.AwayFromZero);
                    quarters.Add(new CnasDasQuarter(q + 1, salary[q], wholeHours, estimated[q]));
                    annual += salary[q];
                    quarterTotals[q] += salary[q];
                    if (estimated[q]) employeeEstimated = true;
                }
                if (employeeEstimated) anyEstimated = true;

                employees.Add(new CnasDasEmployee(
                    e.Id, (e.Nss ?? string.Empty).Trim(), e.LastNameFr, e.FirstNameFr,
                    e.BirthDate, e.HireDate, e.ExitDate, quarters, annual, employeeEstimated));
            }

            employees = employees
                .OrderBy(x => x.LastName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.FirstName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            decimal annualTotal = quarterTotals[0] + quarterTotals[1] + quarterTotals[2] + quarterTotals[3];
            return new CnasDasReport(companyId, year, employer, employees,
                quarterTotals.ToList(), annualTotal, employees.Count, anyEstimated);
        }

        private static readonly int[] AllMonths = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };

        public DasExportValidation ValidateDasForExport(long companyId, int year)
        {
            RequireExport(); // writing the DAS file is guarded as strictly as viewing CNAS
            if (companyId <= 0)
            {
                throw new ArgumentException(
                    "Aucune entreprise active : une déclaration CNAS doit être limitée à une entreprise explicite.",
                    nameof(companyId));
            }

            Company company = _companies.Get(companyId);
            if (company == null)
            {
                throw new ArgumentException("Entreprise introuvable.", nameof(companyId));
            }

            var blockers = new List<DasBlocker>();

            // Company-level: employer number (same rules as CheckReadiness).
            if (CnasIdentityRules.IsEmployerNumberMissing(company.CnasEmployerNumber))
                blockers.Add(new DasBlocker(DasBlockerType.EmployerNumberMissing, 0, null, null));
            else if (CnasIdentityRules.IsEmployerNumberMalformed(company.CnasEmployerNumber))
                blockers.Add(new DasBlocker(DasBlockerType.EmployerNumberMalformed, 0, null, null));

            CnasDasReport das = BuildDas(companyId, year);

            // Nothing to declare (empty year / no payslips): refuse HERE — the single source of
            // truth — rather than let an all-zero header reach disk and fail the post-write check.
            if (das.Employees.Count == 0)
            {
                blockers.Add(new DasBlocker(DasBlockerType.NothingToDeclare, 0, null, null));
                return new DasExportValidation(blockers);
            }

            // Per-employee: identity (shared rules), ASCII name, amount capacity.
            foreach (CnasDasEmployee e in das.Employees)
            {
                string name = (e.LastName + " " + e.FirstName).Trim();

                if (CnasIdentityRules.IsNssMissing(e.Nss))
                    blockers.Add(new DasBlocker(DasBlockerType.NssMissing, e.EmployeeId, name, null));
                else if (CnasIdentityRules.IsNssMalformed(e.Nss))
                    blockers.Add(new DasBlocker(DasBlockerType.NssMalformed, e.EmployeeId, name, null));

                if (CnasIdentityRules.IsBirthDateMissing(e.BirthDate))
                    blockers.Add(new DasBlocker(DasBlockerType.BirthDateMissing, e.EmployeeId, name, null));

                if (!IsAscii(e.LastName) || !IsAscii(e.FirstName))
                    blockers.Add(new DasBlocker(DasBlockerType.NameNotAscii, e.EmployeeId, name, null));

                foreach (CnasDasQuarter q in e.Quarters)
                {
                    if (DasFormat.Amount(q.Salary).Length > DasFileSpec.QuarterSalaryLength)
                        blockers.Add(new DasBlocker(DasBlockerType.AmountExceedsField, e.EmployeeId, name, "T" + q.Number));
                }
            }

            // Structural safety net — the built figures must be internally consistent.
            var quarterCheck = new decimal[4];
            foreach (CnasDasEmployee e in das.Employees)
            {
                decimal empAnnual = 0m;
                for (int q = 0; q < 4; q++) { quarterCheck[q] += e.Quarters[q].Salary; empAnnual += e.Quarters[q].Salary; }
                if (empAnnual != e.AnnualSalary)
                    blockers.Add(new DasBlocker(DasBlockerType.TotalsInconsistent, e.EmployeeId, (e.LastName + " " + e.FirstName).Trim(), null));
            }
            for (int q = 0; q < 4; q++)
            {
                if (quarterCheck[q] != das.QuarterTotals[q])
                    blockers.Add(new DasBlocker(DasBlockerType.TotalsInconsistent, 0, null, "T" + (q + 1)));
            }
            if (das.AnnualTotal != quarterCheck[0] + quarterCheck[1] + quarterCheck[2] + quarterCheck[3])
                blockers.Add(new DasBlocker(DasBlockerType.TotalsInconsistent, 0, null, "annuel"));
            if (das.WorkerCount != das.Employees.Count)
                blockers.Add(new DasBlocker(DasBlockerType.WorkerCountInconsistent, 0, null, null));

            // Cross-check: the DAS annual total must equal the year's DAC cumul (two independent paths).
            decimal dacYear = BuildDac(companyId, year, AllMonths).Assiette;
            if (das.AnnualTotal != dacYear)
                blockers.Add(new DasBlocker(DasBlockerType.DacCrossCheckFailed, 0, null, null));

            return new DasExportValidation(blockers);
        }

        private static bool IsAscii(string s)
        {
            if (s == null) return true;
            foreach (char c in s)
            {
                if (c > (char)127) return false;
            }
            return true;
        }

        /// <summary>A persisted payslip together with the month of the run that produced it.</summary>
        private struct MonthlySlip
        {
            public MonthlySlip(int month, Payslip slip) { Month = month; Slip = slip; }
            public int Month { get; }
            public Payslip Slip { get; }
        }

        /// <summary>Year's payslips grouped by employee, each tagged with its run month (read-only, scoped).</summary>
        private Dictionary<long, List<MonthlySlip>> LoadYearByMonth(long companyId, int year)
        {
            var byEmployee = new Dictionary<long, List<MonthlySlip>>();
            foreach (PayrollRun run in _archive.SearchRuns(companyId, year, null))
            {
                if (run.CompanyId != companyId) continue; // defence in depth

                PayrollRun loaded = _archive.GetRun(run.Id);
                if (loaded == null) continue;

                foreach (Payslip slip in loaded.Payslips)
                {
                    if (slip.WithoutContract) continue; // 1.63.0: « sans contrat » - in no CNAS declaration
                    if (!byEmployee.TryGetValue(slip.EmployeeId, out List<MonthlySlip> list))
                    {
                        list = new List<MonthlySlip>();
                        byEmployee[slip.EmployeeId] = list;
                    }
                    list.Add(new MonthlySlip(run.PeriodMonth, slip));
                }
            }

            return byEmployee;
        }

        /// <summary>The persisted payslips of a company for the given year+months (read-only, scoped).</summary>
        private List<Payslip> LoadPeriodPayslips(long companyId, int year, IReadOnlyList<int> months)
        {
            var result = new List<Payslip>();
            foreach (PayrollRun run in _archive.SearchRuns(companyId, year, null))
            {
                if (run.CompanyId != companyId) continue;                       // defence in depth
                if (months.Count > 0 && !months.Contains(run.PeriodMonth)) continue;

                PayrollRun loaded = _archive.GetRun(run.Id);
                // 1.63.0: a payslip « sans contrat » is in no CNAS declaration - the totals and the effectif
                // are those of the declared payslips alone (left out, not counted with a zero).
                if (loaded != null) result.AddRange(loaded.Payslips.Where(s => !s.WithoutContract));
            }

            return result;
        }

        private Dictionary<long, List<Payslip>> LoadYearPayslips(long companyId, int year)
        {
            var byEmployee = new Dictionary<long, List<Payslip>>();

            foreach (PayrollRun run in _archive.SearchRuns(companyId, year, null))
            {
                // Defence in depth: never fold another company's run into this report.
                if (run.CompanyId != companyId)
                {
                    continue;
                }

                PayrollRun loaded = _archive.GetRun(run.Id);
                if (loaded == null)
                {
                    continue;
                }

                foreach (Payslip slip in loaded.Payslips)
                {
                    if (slip.WithoutContract) continue; // 1.63.0: « sans contrat » - in no CNAS declaration
                    if (!byEmployee.TryGetValue(slip.EmployeeId, out List<Payslip> list))
                    {
                        list = new List<Payslip>();
                        byEmployee[slip.EmployeeId] = list;
                    }

                    list.Add(slip);
                }
            }

            return byEmployee;
        }
    }
}
