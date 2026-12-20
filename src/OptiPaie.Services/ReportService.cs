using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Payroll;

namespace OptiPaie.Services
{
    /// <summary>
    /// The Reports Center. Every report is a pure read-aggregation over the module
    /// services, returned as a uniform <see cref="ReportTable"/>. No SQL, no writes, and
    /// no contact with the payroll engine.
    /// </summary>
    public sealed class ReportService : IReportService
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        // Report keys.
        public const string Headcount = "headcount";
        public const string Turnover = "turnover";
        public const string Attendance = "attendance";
        public const string LeaveLiability = "leave_liability";
        public const string Loans = "loans";
        public const string Training = "training";
        public const string Assets = "assets";
        public const string Recruitment = "recruitment";

        // 1.53.0 - the islands made real: who holds what, what expires, what training cost, which
        // evaluations are done, and the personnel register. Built from existing data only.
        public const string AssetHolders = "asset_holders";
        public const string TrainingExpiry = "training_expiry";
        public const string TrainingCost = "training_cost";
        public const string Evaluations = "evaluations";
        public const string PersonnelRegister = "personnel_register";

        // Optional CACOBATPH declarations — only offered when the active company is a
        // BTPH-sector employer with CACOBATPH enabled. Deliberately a section of their
        // own, never merged with the general HR reports.
        public const string DasCacobatph = "das_cacobatph";
        public const string DacCacobatph = "dac_cacobatph";

        // 1.63.0 - the employees « sans contrat »: their pay of the month and the company total split in two.
        public const string WithoutContract = "without_contract";

        private readonly ICompanyService _companies;
        private readonly IEmployeeService _employees;
        private readonly IAttendanceService _attendance;
        private readonly ILeaveService _leave;
        private readonly ILoanService _loans;
        private readonly IAtsService _ats;
        private readonly IAssetService _assets;
        private readonly ITrainingService _training;
        private readonly OptiPaie.Core.Security.IAccessContext _access;

        /// <summary>Evaluations (1.53.0); wired by composition. Null = the evaluations report is empty.</summary>
        public IPerformanceService Performance { get; set; }

        /// <summary>Contracts (1.53.0), for the exit reason in the personnel register; wired by composition.</summary>
        public IContractService Contracts { get; set; }

        /// <summary>Saved payslips (1.63.0), for the « employés sans contrat » report; wired by composition.</summary>
        public IArchiveService Archive { get; set; }

        /// <summary>1.63.0: where employees « sans contrat » appear (Paramètres → Employés sans contrat).</summary>
        public WithoutContractRules Rules { get; set; } = WithoutContractRules.Defaults;

        /// <summary>1.67.0: the days a month covers when the company has its own pay period.</summary>
        public IPayPeriodService PayPeriods { get; set; }

        public ReportService(
            ICompanyService companies,
            IEmployeeService employees,
            IAttendanceService attendance,
            ILeaveService leave,
            ILoanService loans,
            IAtsService ats,
            IAssetService assets,
            ITrainingService training,
            OptiPaie.Core.Security.IAccessContext access = null)
        {
            _companies = Guard.AgainstNull(companies, nameof(companies));
            _employees = Guard.AgainstNull(employees, nameof(employees));
            _attendance = Guard.AgainstNull(attendance, nameof(attendance));
            _leave = Guard.AgainstNull(leave, nameof(leave));
            _loans = Guard.AgainstNull(loans, nameof(loans));
            _ats = Guard.AgainstNull(ats, nameof(ats));
            _assets = Guard.AgainstNull(assets, nameof(assets));
            _training = Guard.AgainstNull(training, nameof(training));
            _access = access;
        }

        /// <summary>
        /// The module a report belongs to — used to gate it by the SAME view rule the navigation and
        /// services use (<see cref="AccessPolicy.CanOpen"/>). The CACOBATPH salary declarations are
        /// payroll data, so they follow the payroll view rule (read-only never sees them).
        /// </summary>
        private static string ModuleKeyFor(string reportKey)
        {
            switch (reportKey)
            {
                case Headcount:
                case Turnover:
                case PersonnelRegister: return "employees";
                case AssetHolders: return "assets";
                case TrainingExpiry:
                case TrainingCost: return "training";
                case Evaluations: return "performance";
                case Attendance: return "attendance";
                case LeaveLiability: return "leave";
                case Loans: return "loans";
                case Training: return "training";
                case Assets: return "assets";
                case Recruitment: return "recruitment";
                case DasCacobatph:
                case DacCacobatph: return "payroll"; // salary declarations — payroll-domain
                case WithoutContract: return "payroll"; // pay figures — payroll-domain
                default: return "payroll";           // unknown ⇒ the most restrictive (fail safe)
            }
        }

        /// <summary>Whether the signed-in role may run/see a report. Gate off / no context ⇒ true.</summary>
        private bool MayRun(string reportKey)
        {
            if (_access == null || !_access.IsEnforced)
            {
                return true;
            }

            return OptiPaie.Core.Security.AccessPolicy.CanOpen(_access.CurrentRole, ModuleKeyFor(reportKey));
        }

        public IReadOnlyList<ReportDescriptor> GetReports()
        {
            var all = new List<ReportDescriptor>
            {
                new ReportDescriptor(Headcount, "Effectif (roster)", "Effectif", false),
                new ReportDescriptor(Turnover, "Mouvements du personnel (turnover)", "Effectif", false),
                new ReportDescriptor(PersonnelRegister, "Registre du personnel", "Effectif", false),
                new ReportDescriptor(Attendance, "Synthèse de présence", "Présence", true),
                new ReportDescriptor(LeaveLiability, "Passif de congés", "Congés", false),
                new ReportDescriptor(Loans, "Encours des prêts", "Prêts", false),
                new ReportDescriptor(Training, "Conformité formation", "Formation", false),
                new ReportDescriptor(TrainingExpiry, "Formations et habilitations qui expirent", "Formation", false),
                new ReportDescriptor(TrainingCost, "Coût de la formation de l'année", "Formation", false),
                new ReportDescriptor(Assets, "Inventaire du matériel", "Matériel", false),
                new ReportDescriptor(AssetHolders, "Matériel détenu : qui, depuis quand, valeur, en retard", "Matériel", false),
                new ReportDescriptor(Evaluations, "Évaluations faites et non faites de l'année", "Évaluation", false),
                new ReportDescriptor(Recruitment, "Entonnoir de recrutement", "Recrutement", false),
                new ReportDescriptor(WithoutContract, "Employés sans contrat : paie du mois", "Paie", true)
            };

            // The reports library offers ONLY the reports the signed-in role may run — not an
            // all-or-nothing permission. A role that cannot view a module never sees its report.
            return all.Where(r => MayRun(r.Key)).ToList();
        }

        public IReadOnlyList<ReportDescriptor> GetReports(long companyId)
        {
            var reports = new List<ReportDescriptor>(GetReports());

            // The CACOBATPH declarations are a separate section shown only for a BTPH
            // company that has switched the caisse on — never mixed in with the CNAS
            // declarations or the general HR reports. They are salary data, so they are also
            // offered only to a role that may view payroll.
            Company company = _companies.Get(companyId);
            if (company != null && company.BtphSector && company.CacobatphEnabled &&
                MayRun(DasCacobatph))
            {
                reports.Add(new ReportDescriptor(DasCacobatph, "DAS-CACOBATPH — déclaration des salaires", "Déclarations CACOBATPH", false));
                reports.Add(new ReportDescriptor(DacCacobatph, "DAC-CACOBATPH — déclaration des cotisations", "Déclarations CACOBATPH", false));
            }

            return reports;
        }

        public ReportTable Build(string reportKey, long companyId, int year, int month)
        {
            Company company = _companies.Get(companyId);
            string companyName = company != null ? company.NameFr : "—";

            // Building (and therefore exporting) a report is gated exactly as strictly as listing it:
            // a role that may not run this report gets an empty table, never its data.
            if (!MayRun(reportKey))
            {
                return new ReportTable { Title = "Accès refusé", Subtitle = companyName };
            }

            switch (reportKey)
            {
                case Headcount: return HeadcountReport(companyId, companyName);
                case Turnover: return TurnoverReport(companyId, companyName, year);
                case Attendance: return AttendanceReport(companyId, companyName, year, month);
                case LeaveLiability: return LeaveLiabilityReport(companyId, companyName, year);
                case Loans: return LoansReport(companyId, companyName);
                case Training: return TrainingReport(companyId, companyName);
                case Assets: return AssetsReport(companyId, companyName);
                case Recruitment: return RecruitmentReport(companyId, companyName);
                case AssetHolders: return AssetHoldersReport(companyId, companyName);
                case TrainingExpiry: return TrainingExpiryReport(companyId, companyName);
                case TrainingCost: return TrainingCostReport(companyId, companyName, year);
                case Evaluations: return EvaluationsReport(companyId, companyName, year);
                case PersonnelRegister: return PersonnelRegisterReport(companyId, companyName);
                case DasCacobatph: return DasCacobatphReport(companyId, companyName, year);
                case DacCacobatph: return DacCacobatphReport(companyId, companyName, year);
                case WithoutContract: return WithoutContractReport(companyId, companyName, year, month);
                default: return new ReportTable { Title = "Rapport inconnu", Subtitle = companyName };
            }
        }

        // ------------------------------------------------------------------ builders

        private ReportTable HeadcountReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            foreach (Employee e in _employees.GetByCompany(companyId, false).OrderBy(x => x.LastNameFr))
            {
                rows.Add(new[]
                {
                    e.Id.ToString("0000", CultureInfo.InvariantCulture),
                    (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                    Blank(e.Department),
                    Blank(e.Poste),
                    ContractLabel(e.ContractType),
                    e.HireDate.ToString("dd/MM/yyyy", Fr),
                    // Salary is the ONE door-independent gate: a role without ViewSalary (read-only)
                    // sees the roster but no pay figure.
                    OptiPaie.Core.Security.SalaryVisibility.Text(e.BaseSalary, _access, Fr)
                });
            }

            return new ReportTable
            {
                Title = "Effectif — roster",
                Subtitle = companyName + " · " + rows.Count + " employé(s) actif(s)",
                Columns = new[] { "N°", "Employé", "Département", "Poste", "Contrat", "Embauche", "Salaire de base" },
                NumericColumns = new[] { 6 },
                Rows = rows
            };
        }

        private ReportTable TurnoverReport(long companyId, string companyName, int year)
        {
            var employees = _employees.GetByCompany(companyId, true).ToList(); // include inactive for exits
            var rows = new List<IReadOnlyList<string>>();
            int totalHires = 0, totalExits = 0;

            for (int m = 1; m <= 12; m++)
            {
                int hires = employees.Count(e => e.HireDate.Year == year && e.HireDate.Month == m);
                int exits = employees.Count(e => e.ExitDate.HasValue && e.ExitDate.Value.Year == year && e.ExitDate.Value.Month == m);
                totalHires += hires;
                totalExits += exits;
                rows.Add(new[]
                {
                    Capitalize(Fr.DateTimeFormat.GetMonthName(m)),
                    hires.ToString(),
                    exits.ToString(),
                    (hires - exits).ToString()
                });
            }

            rows.Add(new[] { "TOTAL", totalHires.ToString(), totalExits.ToString(), (totalHires - totalExits).ToString() });

            return new ReportTable
            {
                Title = "Mouvements du personnel — " + year,
                Subtitle = companyName + " · " + totalHires + " entrée(s), " + totalExits + " sortie(s)",
                Columns = new[] { "Mois", "Entrées", "Sorties", "Solde" },
                NumericColumns = new[] { 1, 2, 3 },
                Rows = rows
            };
        }

        private string Covered(long companyId, int year, int month)
        {
            OptiPaie.Core.Payroll.PayWindow w = PayPeriods?.GetWindow(companyId, year, month);
            return w == null || w.IsCalendarMonth ? string.Empty
                : " · du " + w.From.ToString("dd/MM/yyyy", Fr) + " au " + w.To.ToString("dd/MM/yyyy", Fr);
        }

        private ReportTable AttendanceReport(long companyId, string companyName, int year, int month)
        {
            var rows = new List<IReadOnlyList<string>>();
            foreach (AttendanceSummary s in _attendance.GetCompanyMonthlySummary(companyId, year, month))
            {
                rows.Add(new[]
                {
                    Blank(s.EmployeeName),
                    s.PresentDays.ToString(),
                    s.AbsentDays.ToString(),
                    s.LateCount.ToString(),
                    s.LeaveDays.ToString(),
                    s.WorkedHours.ToString("0.##", Fr),
                    s.OvertimeHours.ToString("0.##", Fr)
                });
            }

            return new ReportTable
            {
                Title = "Synthèse de présence",
                Subtitle = companyName + " · " + Capitalize(Fr.DateTimeFormat.GetMonthName(month)) + " " + year + Covered(companyId, year, month),
                Columns = new[] { "Employé", "Présents", "Absents", "Retards", "Congés", "Heures", "H. supp." },
                NumericColumns = new[] { 1, 2, 3, 4, 5, 6 },
                Rows = rows
            };
        }

        private ReportTable LeaveLiabilityReport(long companyId, string companyName, int year)
        {
            var rows = new List<IReadOnlyList<string>>();
            decimal totalRemaining = 0m;
            foreach (LeaveBalance b in _leave.GetCompanyBalances(companyId, year))
            {
                totalRemaining += b.Remaining;
                rows.Add(new[]
                {
                    Blank(b.EmployeeName),
                    b.Entitlement.ToString("0.##", Fr),
                    b.Taken.ToString("0.##", Fr),
                    b.Pending.ToString("0.##", Fr),
                    b.Remaining.ToString("0.##", Fr)
                });
            }

            return new ReportTable
            {
                Title = "Passif de congés — " + year,
                Subtitle = companyName + " · " + totalRemaining.ToString("0.##", Fr) + " jour(s) restants au total",
                Columns = new[] { "Employé", "Droit", "Pris", "En attente", "Restant" },
                NumericColumns = new[] { 1, 2, 3, 4 },
                Rows = rows
            };
        }

        private ReportTable LoansReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            decimal totalOutstanding = 0m;
            foreach (LoanSummary l in _loans.GetByCompany(companyId))
            {
                if (l.Status == LoanStatus.Active) totalOutstanding += l.Outstanding;
                rows.Add(new[]
                {
                    Blank(l.EmployeeName),
                    l.Principal.ToString("N2", Fr),
                    l.Repaid.ToString("N2", Fr),
                    l.Outstanding.ToString("N2", Fr),
                    LoanStatusLabel(l.Status)
                });
            }

            return new ReportTable
            {
                Title = "Encours des prêts",
                Subtitle = companyName + " · encours actif " + totalOutstanding.ToString("N2", Fr) + " DA",
                Columns = new[] { "Employé", "Montant", "Remboursé", "Reste dû", "Statut" },
                NumericColumns = new[] { 1, 2, 3 },
                Rows = rows
            };
        }

        private ReportTable TrainingReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            decimal totalCost = 0m;
            foreach (TrainingSummary t in _training.GetByCompany(companyId))
            {
                totalCost += t.Cost;
                rows.Add(new[]
                {
                    Blank(t.Title),
                    Blank(t.Category),
                    TrainingStatusLabel(t.Status),
                    t.ParticipantCount.ToString(),
                    t.CompletedCount.ToString(),
                    t.Cost.ToString("N2", Fr)
                });
            }

            return new ReportTable
            {
                Title = "Conformité formation",
                Subtitle = companyName + " · budget total " + totalCost.ToString("N2", Fr) + " DA",
                Columns = new[] { "Formation", "Domaine", "Statut", "Participants", "Réussis", "Coût" },
                NumericColumns = new[] { 3, 4, 5 },
                Rows = rows
            };
        }

        private ReportTable AssetsReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            decimal totalValue = 0m;
            foreach (AssetSummary a in _assets.GetByCompany(companyId))
            {
                totalValue += a.PurchaseValue;
                rows.Add(new[]
                {
                    Blank(a.Name),
                    AssetCategoryLabel(a.Category),
                    Blank(a.SerialNumber),
                    a.PurchaseValue.ToString("N2", Fr),
                    Blank(a.HolderName),
                    AssetStatusLabel(a.Status)
                });
            }

            return new ReportTable
            {
                Title = "Inventaire du matériel",
                Subtitle = companyName + " · valeur totale " + totalValue.ToString("N2", Fr) + " DA",
                Columns = new[] { "Matériel", "Catégorie", "N° série", "Valeur", "Détenteur", "Statut" },
                NumericColumns = new[] { 3 },
                Rows = rows
            };
        }

        private ReportTable AssetHoldersReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            decimal total = 0m, overdueValue = 0m;
            int overdue = 0;
            IReadOnlyList<AssetAssignmentSummary> held = _assets.GetHeldByCompany(companyId);
            // Overdue first (a leaver still holding an item), then by holder.
            foreach (AssetAssignmentSummary a in held.OrderByDescending(x => x.HolderLeft).ThenBy(x => x.EmployeeName).ThenBy(x => x.AssignedDate))
            {
                total += a.PurchaseValue;
                if (a.HolderLeft) { overdue++; overdueValue += a.PurchaseValue; }
                rows.Add(new[]
                {
                    Blank(a.EmployeeName),
                    Blank(a.AssetName),
                    Blank(a.SerialNumber),
                    a.AssignedDate.ToString("dd/MM/yyyy", Fr),
                    a.PurchaseValue.ToString("N2", Fr),
                    a.HolderLeft
                        ? "EN RETARD — parti" + (a.HolderExitDate.HasValue ? " le " + a.HolderExitDate.Value.ToString("dd/MM/yyyy", Fr) : "") + ", non rendu"
                        : "En poste"
                });
            }
            if (rows.Count > 0)
                rows.Add(new[] { "TOTAL", rows.Count + " article(s)", "", "", total.ToString("N2", Fr), overdue + " en retard (" + overdueValue.ToString("N2", Fr) + " DA)" });

            return new ReportTable
            {
                Title = "Matériel détenu",
                Subtitle = companyName + " · " + held.Count + " article(s) détenu(s), valeur " + total.ToString("N2", Fr) + " DA · en retard : "
                    + overdue + " article(s), " + overdueValue.ToString("N2", Fr) + " DA",
                Columns = new[] { "Détenteur", "Matériel", "N° série", "Depuis", "Valeur (DA)", "Situation" },
                NumericColumns = new[] { 4 },
                Rows = rows
            };
        }

        private ReportTable TrainingExpiryReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            int soon = 0, expired = 0;
            foreach (TrainingExpiryItem t in _training.GetExpiries(companyId))
            {
                if (t.DaysLeft < 0) expired++;
                else if (t.DaysLeft <= 30) soon++;
                rows.Add(new[]
                {
                    Blank(t.EmployeeName),
                    Blank(t.Title),
                    Blank(t.Provider),
                    t.ExpiryDate.ToString("dd/MM/yyyy", Fr),
                    t.DaysLeft < 0 ? "EXPIRÉE depuis " + (-t.DaysLeft) + " j"
                        : t.DaysLeft == 0 ? "EXPIRE AUJOURD'HUI"
                        : t.DaysLeft <= 30 ? "expire dans " + t.DaysLeft + " j"
                        : "valide (" + t.DaysLeft + " j)"
                });
            }

            return new ReportTable
            {
                Title = "Formations et habilitations : expirations",
                // Only dates the user typed: no legal validity period is assumed.
                Subtitle = companyName + " · " + soon + " expire(nt) dans les 30 jours · " + expired + " déjà expirée(s) · dates saisies par l'utilisateur",
                Columns = new[] { "Employé", "Formation / habilitation", "Organisme", "Expire le", "Situation" },
                NumericColumns = new int[0],
                Rows = rows
            };
        }

        private ReportTable TrainingCostReport(long companyId, string companyName, int year)
        {
            var rows = new List<IReadOnlyList<string>>();
            IReadOnlyList<TrainingCostItem> items = _training.GetCosts(companyId, year);
            decimal company = 0m;
            foreach (IGrouping<long, TrainingCostItem> g in items.GroupBy(i => i.EmployeeId))
            {
                decimal mine = 0m;
                foreach (TrainingCostItem i in g)
                {
                    mine += i.Share;
                    rows.Add(new[]
                    {
                        Blank(i.EmployeeName), Blank(i.Title), i.StartDate.ToString("dd/MM/yyyy", Fr),
                        i.SessionCost.ToString("N2", Fr), i.Participants.ToString(Fr), i.Share.ToString("N2", Fr)
                    });
                }
                company += mine;
                rows.Add(new[] { "Total " + g.First().EmployeeName, "", "", "", "", mine.ToString("N2", Fr) });
            }
            if (rows.Count > 0) rows.Add(new[] { "TOTAL ENTREPRISE " + year, "", "", "", "", company.ToString("N2", Fr) });

            return new ReportTable
            {
                Title = "Coût de la formation " + year,
                Subtitle = companyName + " · total " + company.ToString("N2", Fr) + " DA · coût d'une session partagé à parts égales entre ses participants",
                Columns = new[] { "Employé", "Formation", "Date", "Coût de la session", "Participants", "Part de l'employé (DA)" },
                NumericColumns = new[] { 3, 5 },
                Rows = rows
            };
        }

        private ReportTable EvaluationsReport(long companyId, string companyName, int year)
        {
            var rows = new List<IReadOnlyList<string>>();
            int done = 0, notDone = 0;
            if (Performance != null)
            {
                foreach (PeriodSummary p in Performance.GetPeriods(companyId)
                    .Where(x => x.StartDate.Year <= year && x.EndDate.Year >= year).OrderBy(x => x.StartDate))
                {
                    foreach (EvaluationSummary e in Performance.GetEvaluationBoard(p.PeriodId))
                    {
                        bool isDone = e.Status == EvaluationStatus.Done;
                        if (isDone) done++; else notDone++;
                        rows.Add(new[]
                        {
                            Blank(p.Name), Blank(e.EmployeeName), Blank(e.Department),
                            isDone ? "Faite" : "NON FAITE",
                            isDone && e.EvaluatedDate.HasValue ? e.EvaluatedDate.Value.ToString("dd/MM/yyyy", Fr) : "",
                            isDone ? e.TotalScore.ToString("0.#", Fr) + " / 100" : "",
                            isDone ? Blank(e.Evaluator) : ""
                        });
                    }
                }
            }

            return new ReportTable
            {
                Title = "Évaluations " + year + " : faites et non faites",
                Subtitle = companyName + " · " + done + " faite(s) · " + notDone + " non faite(s)",
                Columns = new[] { "Période", "Employé", "Département", "Situation", "Date", "Note", "Évaluateur" },
                NumericColumns = new int[0],
                Rows = rows
            };
        }

        /// <summary>
        /// Registre du personnel, in hiring order, built ONLY from data the program already holds:
        /// name, birth (date and place), qualification (= the employee's « Catégorie »), post, hire
        /// date, contract type, exit date and exit reason (= the reason typed when the contract was
        /// terminated, the last line of its notes). No column is invented.
        /// </summary>
        public IReadOnlyList<PersonnelRegisterRow> GetPersonnelRegister(long companyId)
        {
            var rows = new List<PersonnelRegisterRow>();
            int n = 0;
            bool keepWithout = (Rules ?? WithoutContractRules.Defaults).InRegister;
            foreach (Employee e in _employees.GetByCompany(companyId, true).OrderBy(x => x.HireDate).ThenBy(x => x.Id))
            {
                // 1.63.0: an employee « sans contrat » is not in the register unless the setting says so.
                if (!keepWithout && WithoutContractRules.IsWithoutContractNow(_employees.GetContractKinds(e.Id), e)) continue;
                string reason = null;
                if (e.ExitDate.HasValue && Contracts != null)
                {
                    ContractSummary last = Contracts.GetByEmployee(e.Id)
                        .Where(c => c.Status == ContractStatus.Terminated)
                        .OrderByDescending(c => c.EndDate ?? DateTime.MinValue).FirstOrDefault();
                    if (last != null)
                    {
                        string notes = Contracts.Get(last.ContractId)?.Notes;
                        if (!string.IsNullOrWhiteSpace(notes))
                            reason = notes.Replace("\r", "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
                    }
                }
                rows.Add(new PersonnelRegisterRow
                {
                    Order = ++n,
                    EmployeeId = e.Id,
                    NameFr = (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                    NameAr = (e.LastNameAr + " " + e.FirstNameAr).Trim(),
                    BirthDate = e.BirthDate,
                    BirthPlace = e.BirthPlace,
                    Qualification = e.Category,
                    Post = e.Poste,
                    HireDate = e.HireDate,
                    ContractType = e.ContractType,
                    ExitDate = e.ExitDate,
                    ExitReason = reason
                });
            }
            return rows;
        }

        private ReportTable PersonnelRegisterReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            IReadOnlyList<PersonnelRegisterRow> reg = GetPersonnelRegister(companyId);
            foreach (PersonnelRegisterRow r in reg)
            {
                rows.Add(new[]
                {
                    r.Order.ToString(Fr), Blank(r.NameFr),
                    (r.BirthDate.HasValue ? r.BirthDate.Value.ToString("dd/MM/yyyy", Fr) : "") + (string.IsNullOrWhiteSpace(r.BirthPlace) ? "" : " à " + r.BirthPlace.Trim()),
                    Blank(r.Qualification), Blank(r.Post), r.HireDate.ToString("dd/MM/yyyy", Fr), ContractLabel(r.ContractType),
                    r.ExitDate.HasValue ? r.ExitDate.Value.ToString("dd/MM/yyyy", Fr) : "", r.ExitDate.HasValue ? Blank(r.ExitReason) : ""
                });
            }

            return new ReportTable
            {
                Title = "Registre du personnel",
                Subtitle = companyName + " · " + reg.Count + " inscrit(s), par ordre d'embauche",
                Columns = new[] { "N° d'ordre", "Nom et prénom", "Naissance (date et lieu)", "Qualification", "Poste", "Entrée", "Contrat", "Sortie", "Motif de sortie" },
                NumericColumns = new int[0],
                Rows = rows
            };
        }

        private ReportTable RecruitmentReport(long companyId, string companyName)
        {
            var rows = new List<IReadOnlyList<string>>();
            int totalCandidates = 0, totalHired = 0;
            foreach (JobPostingSummary p in _ats.GetPostingsByCompany(companyId))
            {
                totalCandidates += p.CandidateCount;
                totalHired += p.HiredCount;
                rows.Add(new[]
                {
                    Blank(p.Title),
                    JobStatusLabel(p.Status),
                    p.Positions.ToString(),
                    p.CandidateCount.ToString(),
                    p.HiredCount.ToString()
                });
            }

            return new ReportTable
            {
                Title = "Entonnoir de recrutement",
                Subtitle = companyName + " · " + totalCandidates + " candidat(s), " + totalHired + " recruté(s)",
                Columns = new[] { "Poste", "Statut", "Postes", "Candidats", "Recrutés" },
                NumericColumns = new[] { 2, 3, 4 },
                Rows = rows
            };
        }

        // ------------------------------------------------------ CACOBATPH declarations

        /// <summary>
        /// DAS-CACOBATPH — the annual salary declaration. Lists, per active employee, the
        /// annual cotisable base (the salaire de base projected over twelve months, the same
        /// base the CACOBATPH is levied on). It reads only the personnel register; it never
        /// touches the payroll engine or its computed values.
        /// </summary>
        private ReportTable DasCacobatphReport(long companyId, string companyName, int year)
        {
            var rows = new List<IReadOnlyList<string>>();
            decimal totalAnnual = 0m;
            foreach (Employee e in DeclaredRoster(companyId, year).OrderBy(x => x.LastNameFr))
            {
                decimal annualBase = e.BaseSalary * 12m;
                totalAnnual += annualBase;
                rows.Add(new[]
                {
                    e.Id.ToString("0000", CultureInfo.InvariantCulture),
                    (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                    Blank(e.Poste),
                    e.BaseSalary.ToString("N2", Fr),
                    annualBase.ToString("N2", Fr)
                });
            }

            if (rows.Count > 0)
            {
                rows.Add(new[] { "", "TOTAL", "", "", totalAnnual.ToString("N2", Fr) });
            }

            return new ReportTable
            {
                Title = "DAS-CACOBATPH — déclaration annuelle des salaires " + year,
                Subtitle = companyName + " · base annuelle projetée (salaire de base × 12) · " +
                           totalAnnual.ToString("N2", Fr) + " DA",
                Columns = new[] { "N°", "Employé", "Poste", "Base mensuelle", "Base annuelle cotisable" },
                NumericColumns = new[] { 3, 4 },
                Rows = rows
            };
        }

        /// <summary>
        /// DAC-CACOBATPH — the annual contributions declaration. For each active employee it
        /// applies the CACOBATPH rates (Congé Payé 12,21 %, Chômage-Intempéries 0,375 % employer
        /// + 0,375 % employee) to the annual cotisable base via <see cref="CacobatphCalculator"/>.
        /// A read-only projection over the register — the payroll engine is never involved.
        /// </summary>
        private ReportTable DacCacobatphReport(long companyId, string companyName, int year)
        {
            var rows = new List<IReadOnlyList<string>>();
            decimal totalBase = 0m, totalConge = 0m, totalChomEmp = 0m, totalChomSal = 0m, totalEmployer = 0m, totalEmployee = 0m;
            foreach (Employee e in DeclaredRoster(companyId, year).OrderBy(x => x.LastNameFr))
            {
                decimal annualBase = e.BaseSalary * 12m;
                CacobatphResult c = CacobatphCalculator.Compute(annualBase);
                totalBase += c.Base;
                totalConge += c.CongePaye;
                totalChomEmp += c.ChomageEmployer;
                totalChomSal += c.ChomageEmployee;
                totalEmployer += c.EmployerTotal;
                totalEmployee += c.EmployeeTotal;
                rows.Add(new[]
                {
                    (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                    c.Base.ToString("N2", Fr),
                    c.CongePaye.ToString("N2", Fr),
                    c.ChomageEmployer.ToString("N2", Fr),
                    c.ChomageEmployee.ToString("N2", Fr),
                    c.EmployerTotal.ToString("N2", Fr),
                    c.EmployeeTotal.ToString("N2", Fr)
                });
            }

            if (rows.Count > 0)
            {
                rows.Add(new[]
                {
                    "TOTAL",
                    totalBase.ToString("N2", Fr),
                    totalConge.ToString("N2", Fr),
                    totalChomEmp.ToString("N2", Fr),
                    totalChomSal.ToString("N2", Fr),
                    totalEmployer.ToString("N2", Fr),
                    totalEmployee.ToString("N2", Fr)
                });
            }

            return new ReportTable
            {
                Title = "DAC-CACOBATPH — déclaration annuelle des cotisations " + year,
                Subtitle = companyName + " · cotisation totale employeur " + totalEmployer.ToString("N2", Fr) +
                           " DA · salarié " + totalEmployee.ToString("N2", Fr) + " DA",
                Columns = new[] { "Employé", "Base annuelle", "Congé Payé 12,21%", "Chôm.-Int. patr. 0,375%", "Chôm.-Int. sal. 0,375%", "Total employeur", "Total salarié" },
                NumericColumns = new[] { 1, 2, 3, 4, 5, 6 },
                Rows = rows
            };
        }

        /// <summary>
        /// 1.63.0 - « Employés sans contrat : paie du mois ». From the month's SAVED payslips (as the livre de
        /// paie): one row per employee paid « sans contrat » (gross, his own deductions, net), then the company
        /// total split between the two kinds - « sans contrat », « avec contrat », and the whole company.
        /// </summary>
        public ReportTable WithoutContractReport(long companyId, string companyName, int year, int month)
        {
            var slips = new List<Payslip>();
            if (Archive != null)
            {
                foreach (PayrollRun run in Archive.SearchRuns(companyId, year, month))
                {
                    if (run.CompanyId != companyId || run.PeriodYear != year || run.PeriodMonth != month) continue;
                    PayrollRun loaded = Archive.GetRun(run.Id);
                    if (loaded?.Payslips != null) slips.AddRange(loaded.Payslips.Where(p => p.Status == PayslipStatus.Active));
                }
            }

            var names = _employees.GetByCompany(companyId, true).ToDictionary(e => e.Id, e => (e.LastNameFr + " " + e.FirstNameFr).Trim());
            string Name(long id) => names.TryGetValue(id, out string n) ? n : "#" + id.ToString("0000", CultureInfo.InvariantCulture);

            List<Payslip> without = slips.Where(p => p.WithoutContract).OrderBy(p => Name(p.EmployeeId), StringComparer.CurrentCultureIgnoreCase).ToList();
            List<Payslip> with = slips.Where(p => !p.WithoutContract).ToList();

            var rows = new List<IReadOnlyList<string>>();
            foreach (Payslip p in without)
            {
                rows.Add(new[]
                {
                    Name(p.EmployeeId),
                    p.SalaireBrut.ToString("N2", Fr),
                    (p.SalaireBrut - p.NetSalaire).ToString("N2", Fr),
                    p.NetSalaire.ToString("N2", Fr)
                });
            }

            string[] Total(string label, List<Payslip> group) => new[]
            {
                label + " (" + group.Select(p => p.EmployeeId).Distinct().Count() + ")",
                group.Sum(p => p.SalaireBrut).ToString("N2", Fr),
                group.Sum(p => p.SalaireBrut - p.NetSalaire).ToString("N2", Fr),
                group.Sum(p => p.NetSalaire).ToString("N2", Fr)
            };

            if (slips.Count > 0)
            {
                rows.Add(Total("TOTAL sans contrat", without));
                rows.Add(Total("TOTAL avec contrat", with));
                rows.Add(Total("TOTAL entreprise", slips));
            }

            return new ReportTable
            {
                Title = "Employés sans contrat : paie du mois",
                Subtitle = companyName + " · " + Capitalize(Fr.DateTimeFormat.GetMonthName(month)) + " " + year
                    + (slips.Count == 0 ? " · aucun bulletin enregistré pour ce mois" : " · net sans contrat "
                        + without.Sum(p => p.NetSalaire).ToString("N2", Fr) + " DA sur " + slips.Sum(p => p.NetSalaire).ToString("N2", Fr) + " DA"),
                Columns = new[] { "Employé", "Brut", "Retenues", "Net à payer" },
                NumericColumns = new[] { 1, 2, 3 },
                Rows = rows
            };
        }

        /// <summary>
        /// 1.63.0: the active employees the two CACOBATPH declarations list - an employee « sans contrat »
        /// (this month for the current year, December for a past year) is in no official declaration, and
        /// the totals are those of the others alone.
        /// </summary>
        private IEnumerable<Employee> DeclaredRoster(long companyId, int year)
        {
            DateTime today = DateTime.Today;
            int month = year == today.Year ? today.Month : 12;
            IReadOnlyDictionary<long, bool> without = _employees.WithoutContractIn(companyId, year, month);
            return _employees.GetByCompany(companyId, false)
                .Where(e => !(without.TryGetValue(e.Id, out bool w) && w));
        }

        // ------------------------------------------------------------------ labels

        private static string Blank(string v) => string.IsNullOrWhiteSpace(v) ? "—" : v;
        private static string Capitalize(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], Fr) + s.Substring(1);

        private static string ContractLabel(ContractType t)
        {
            switch (t)
            {
                case ContractType.Cdi: return "CDI";
                case ContractType.Cdd: return "CDD";
                case ContractType.Apprenticeship: return "Apprentissage";
                case ContractType.Internship: return "Stage";
                default: return "Autre";
            }
        }

        private static string LoanStatusLabel(LoanStatus s)
        {
            switch (s)
            {
                case LoanStatus.Active: return "En cours";
                case LoanStatus.Settled: return "Soldé";
                case LoanStatus.Suspended: return "Suspendu";
                default: return "Annulé";
            }
        }

        private static string TrainingStatusLabel(TrainingStatus s)
        {
            switch (s)
            {
                case TrainingStatus.Planned: return "Planifiée";
                case TrainingStatus.Ongoing: return "En cours";
                case TrainingStatus.Completed: return "Terminée";
                default: return "Annulée";
            }
        }

        private static string AssetStatusLabel(AssetStatus s)
        {
            switch (s)
            {
                case AssetStatus.Available: return "Disponible";
                case AssetStatus.Assigned: return "Attribué";
                case AssetStatus.UnderRepair: return "En réparation";
                default: return "Réformé";
            }
        }

        private static string AssetCategoryLabel(AssetCategory c)
        {
            switch (c)
            {
                case AssetCategory.Laptop: return "Ordinateur";
                case AssetCategory.Phone: return "Téléphone";
                case AssetCategory.Vehicle: return "Véhicule";
                case AssetCategory.Uniform: return "Tenue / EPI";
                case AssetCategory.Tool: return "Outillage";
                default: return "Autre";
            }
        }

        private static string JobStatusLabel(JobStatus s)
        {
            switch (s)
            {
                case JobStatus.Open: return "Ouverte";
                case JobStatus.Closed: return "Fermée";
                default: return "Pourvue";
            }
        }
    }
}
