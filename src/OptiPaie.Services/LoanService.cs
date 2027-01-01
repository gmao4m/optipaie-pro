using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Common.Constants;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Services
{
    /// <summary>
    /// Loan / salary-advance orchestration. Owns ALL loan rules so every screen and the
    /// payroll chain agree:
    ///   • every movement is written to an append-only LEDGER (LoanMovements, 0048) and the balance
    ///     is COMPUTED from it (<see cref="LoanLedgerMath"/>) — never a stored figure;
    ///   • ONE deduction per loan and payroll period, ever: the LoanRepayments row (unique per loan
    ///     and period) is the lock, written in the payslip's own transaction (<see cref="IPayrollLoanRecorder"/>);
    ///   • a month already repaid BY HAND is not withheld again on the payslip;
    ///   • a deduction that sits on a payslip can only be undone with that payslip (correction or
    ///     deletion), never removed from the loan screen, and a loan already withheld cannot be deleted;
    ///   • when the net could not take the whole instalment the rest is POSTPONED (recorded, carried
    ///     to the next month, printed on the payslip) — never lost, never taken twice.
    /// The payroll engine is never modified.
    /// </summary>
    public sealed class LoanService : ILoanService, IPayrollLoanRecorder, IRecoveryFloorProvider
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly OptiPaie.Core.Security.IAccessContext _access;

        public LoanService(IUnitOfWorkFactory unitOfWorkFactory, OptiPaie.Core.Security.IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _access = access;
        }

        /// <summary>Optional audit sink (no-op unless wired by composition).</summary>
        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;

        // ===================================================================== create / edit

        public Result<long> Save(Loan loan)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            if (loan == null)
            {
                return Result.Fail<long>("Aucun prêt.", "Loan_Required");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (loan.EmployeeId <= 0 || !uow.Employees.ExistsById(loan.EmployeeId))
                {
                    return Result.Fail<long>("Employé introuvable.", "Loan_EmployeeNotFound");
                }

                if (loan.Principal <= 0m)
                {
                    return Result.Fail<long>("Le montant du prêt doit être positif.", "Loan_PrincipalInvalid");
                }

                if (loan.MonthlyInstallment <= 0m)
                {
                    return Result.Fail<long>("La mensualité doit être positive.", "Loan_InstallmentInvalid");
                }

                if (loan.MonthlyInstallment > loan.Principal)
                {
                    return Result.Fail<long>(
                        "La mensualité ne peut pas dépasser le montant du prêt.", "Loan_InstallmentTooLarge");
                }

                if (loan.StartMonth < 1 || loan.StartMonth > 12)
                {
                    return Result.Fail<long>("Mois de début invalide.", "Loan_StartMonthInvalid");
                }

                if (loan.StartYear < 2000 || loan.StartYear > 2100)
                {
                    return Result.Fail<long>("Année de début invalide.", "Loan_StartYearInvalid");
                }

                if (loan.Id > 0)
                {
                    return Edit(uow, loan);
                }

                uow.BeginTransaction();
                try
                {
                    loan.Status = LoanStatus.Active;
                    long newId = uow.Loans.Insert(loan);
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = newId,
                        EmployeeId = loan.EmployeeId,
                        Kind = LoanMovementKind.Granted,
                        Year = loan.StartYear,
                        Month = loan.StartMonth,
                        Amount = loan.Principal,
                        BalanceAfter = loan.Principal,
                        Note = loan.Type == LoanType.Advance ? "Avance accordée" : "Prêt accordé"
                    });
                    uow.Commit();
                    Audit.Record("Loan", newId, AuditAction.Created, "Prêt créé", null, loan.Principal.ToString(Inv));
                    return Result.Ok(newId);
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        /// <summary>
        /// An edit changes the FUTURE only: months already withheld stay exactly as their payslips
        /// show them (they are tied to those payslips). A change of the amount granted is recorded
        /// as an « Adjusted » movement; once anything was recovered, the loan cannot move to another
        /// employee and the amount granted cannot fall below what was recovered.
        /// </summary>
        private Result<long> Edit(IUnitOfWork uow, Loan loan)
        {
            Loan existing = uow.Loans.GetById(loan.Id);
            if (existing == null)
            {
                return Result.Fail<long>("Prêt introuvable.", "Loan_NotFound");
            }

            List<LoanMovement> movements = uow.Loans.GetMovements(loan.Id).ToList();
            LoanLedgerTotals totals = LoanLedgerMath.Totals(movements);

            if (loan.EmployeeId != existing.EmployeeId && (totals.Recovered > 0m || uow.Loans.GetRepayments(loan.Id).Any()))
            {
                return Result.Fail<long>(
                    "Ce prêt a déjà été remboursé en partie : il ne peut plus être attribué à un autre employé.",
                    "Loan_EmployeeLocked");
            }

            if (loan.Principal < totals.Recovered)
            {
                return Result.Fail<long>(
                    "Le montant ne peut pas être inférieur au total déjà remboursé.", "Loan_PrincipalBelowRepaid");
            }

            loan.CreatedAtUtc = existing.CreatedAtUtc;
            // Status is managed through SetStatus / repayments, not by an edit.
            loan.Status = existing.Status;

            uow.BeginTransaction();
            try
            {
                uow.Loans.Update(loan);

                var changes = new List<string>();
                if (existing.MonthlyInstallment != loan.MonthlyInstallment)
                    changes.Add("mensualité " + Money(existing.MonthlyInstallment) + " → " + Money(loan.MonthlyInstallment));
                if (existing.StartYear != loan.StartYear || existing.StartMonth != loan.StartMonth)
                    changes.Add("premier mois " + existing.StartMonth.ToString("00") + "/" + existing.StartYear + " → " + loan.StartMonth.ToString("00") + "/" + loan.StartYear);
                if (existing.Type != loan.Type)
                    changes.Add("type " + existing.Type + " → " + loan.Type);
                if (existing.EmployeeId != loan.EmployeeId)
                    changes.Add("employé modifié");

                decimal delta = loan.Principal - existing.Principal;
                if (delta != 0m || changes.Count > 0)
                {
                    if (delta != 0m) changes.Insert(0, "montant " + Money(existing.Principal) + " → " + Money(loan.Principal));
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = loan.Id,
                        EmployeeId = loan.EmployeeId,
                        Kind = LoanMovementKind.Adjusted,
                        Amount = delta,
                        BalanceAfter = totals.Remaining + delta,
                        Note = "Modifié (les mois déjà retenus ne changent pas) : " + string.Join(" ; ", changes)
                    });
                }

                ReconcileStatus(uow, loan.Id);
                uow.Commit();
            }
            catch (ConcurrencyException)
            {
                uow.Rollback();
                return Result.Fail<long>(ConcurrencyException.UserMessage, ErrorCodes.Concurrency);
            }
            catch
            {
                uow.Rollback();
                throw;
            }

            Audit.Record("Loan", loan.Id, AuditAction.Updated, "Prêt modifié");
            return Result.Ok(loan.Id);
        }

        public Result SetStatus(long id, LoanStatus status)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Loan loan = uow.Loans.GetById(id);
                if (loan == null)
                {
                    return Result.Fail("Prêt introuvable.", "Loan_NotFound");
                }

                if (loan.Status == LoanStatus.Cancelled && status != LoanStatus.Cancelled)
                {
                    return Result.Fail("Un prêt annulé ne peut pas être réactivé : créez un nouveau prêt pour le reste dû.", "Loan_CancelledFinal");
                }

                if (loan.Status == status)
                {
                    return Result.Ok();
                }

                LoanStatus old = loan.Status;
                uow.BeginTransaction();
                try
                {
                    if (status == LoanStatus.Cancelled)
                    {
                        // The rest is written off — recorded, so the books still close:
                        // granted = recovered + written off + remaining (0).
                        LoanLedgerTotals totals = LoanLedgerMath.Totals(uow.Loans.GetMovements(id));
                        if (totals.Remaining > 0m)
                        {
                            uow.Loans.InsertMovement(new LoanMovement
                            {
                                LoanId = id,
                                EmployeeId = loan.EmployeeId,
                                Kind = LoanMovementKind.Cancelled,
                                Amount = totals.Remaining,
                                BalanceAfter = 0m,
                                Note = "Prêt annulé : reste abandonné"
                            });
                        }
                    }

                    loan.Status = status;
                    uow.Loans.Update(loan);
                    uow.Commit();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }

                Audit.Record("Loan", id, AuditAction.StatusChanged, "Statut du prêt modifié", old.ToString(), status.ToString());
                return Result.Ok();
            }
        }

        /// <summary>
        /// A loan with nothing recovered yet can be deleted. Once a payslip withheld it (or the
        /// employee repaid part by hand) it cannot: deleting it would erase the record of money
        /// already taken from the worker. Cancel it instead (the rest is written off, recorded).
        /// </summary>
        public Result Delete(long id)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Loan loan = uow.Loans.GetById(id);
                if (loan == null)
                {
                    return Result.Ok();
                }

                List<LoanRepayment> live = uow.Loans.GetRepayments(id).ToList();
                LoanLedgerTotals totals = LoanLedgerMath.Totals(uow.Loans.GetMovements(id));
                if (live.Count > 0 || totals.Recovered > 0m)
                {
                    string months = string.Join(", ", live.Select(r => r.Month.ToString("00") + "/" + r.Year));
                    return Result.Fail(
                        "Ce prêt a déjà été remboursé (" + Money(totals.Recovered) + " DA" + (months.Length > 0 ? " : " + months : "") + "). "
                        + "Il ne peut plus être supprimé, sinon la trace de l'argent retenu disparaîtrait. "
                        + "Pour arrêter les retenues, suspendez-le ou annulez-le.",
                        "Loan_DeleteRecovered");
                }

                uow.BeginTransaction();
                try
                {
                    uow.Loans.SoftDelete(id);
                    uow.Commit();
                    Audit.Record("Loan", id, AuditAction.Deleted, "Prêt supprimé (aucune retenue)");
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        // ===================================================================== reads

        public Loan Get(long id)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Loans.GetById(id);
            }
        }

        public LoanSummary GetSummary(long loanId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Loan loan = uow.Loans.GetById(loanId);
                return loan == null ? null : Summarise(uow, loan, uow.Loans.GetIssuedPeriods(loan.EmployeeId));
            }
        }

        public IReadOnlyList<LoanSummary> GetByEmployee(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                IReadOnlyCollection<int> issued = uow.Loans.GetIssuedPeriods(employeeId);
                return uow.Loans.GetByEmployee(employeeId).Select(l => Summarise(uow, l, issued)).ToList();
            }
        }

        public IReadOnlyList<LoanSummary> GetByCompany(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                var names = uow.Employees.GetByCompany(companyId)
                    .ToDictionary(e => e.Id, e => (e.LastNameFr + " " + e.FirstNameFr).Trim());

                // 1.64.0 (speed): the company's movements, repayments and issued months in three reads, not three per loan.
                CompanyLedger book = CompanyLedger.Read(uow, companyId);
                var result = new List<LoanSummary>();
                foreach (Loan loan in uow.Loans.GetByCompany(companyId))
                {
                    LoanSummary summary = Summarise(loan, book.Movements(loan.Id), book.Repayments(loan.Id), book.Issued(loan.EmployeeId));
                    names.TryGetValue(loan.EmployeeId, out string name);
                    summary.EmployeeName = name;
                    result.Add(summary);
                }

                return result;
            }
        }

        public IReadOnlyList<LoanBookRow> GetCompanyBook(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                var names = uow.Employees.GetByCompany(companyId)
                    .ToDictionary(e => e.Id, e => (e.LastNameFr + " " + e.FirstNameFr).Trim());
                CompanyLedger book = CompanyLedger.Read(uow, companyId);
                var result = new List<LoanBookRow>();
                foreach (Loan loan in uow.Loans.GetByCompany(companyId))
                {
                    List<LoanMovement> movements = book.Movements(loan.Id);
                    List<LoanRepayment> repayments = book.Repayments(loan.Id);
                    IReadOnlyCollection<int> issued = book.Issued(loan.EmployeeId);
                    LoanSummary summary = Summarise(loan, movements, repayments, issued);
                    names.TryGetValue(loan.EmployeeId, out string name);
                    summary.EmployeeName = name;
                    result.Add(new LoanBookRow
                    {
                        Loan = loan,
                        Summary = summary,
                        Repayments = repayments,
                        Schedule = BuildSchedule(loan, movements, repayments, issued)
                    });
                }

                return result;
            }
        }

        /// <summary>1.64.0 (speed): the company's loan ledger, repayments and issued months, read once.</summary>
        private sealed class CompanyLedger
        {
            private Dictionary<long, List<LoanMovement>> _movements;
            private Dictionary<long, List<LoanRepayment>> _repayments;
            private IReadOnlyDictionary<long, IReadOnlyCollection<int>> _issued;
            private static readonly IReadOnlyCollection<int> NoPeriods = new HashSet<int>();

            public static CompanyLedger Read(IUnitOfWork uow, long companyId) => new CompanyLedger
            {
                _movements = uow.Loans.GetMovementsByCompany(companyId).GroupBy(m => m.LoanId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Id).ToList()),
                _repayments = uow.Loans.GetRepaymentsByCompany(companyId).GroupBy(r => r.LoanId).ToDictionary(g => g.Key, g => g.ToList()),
                _issued = uow.Loans.GetIssuedPeriodsByCompany(companyId)
            };

            public List<LoanMovement> Movements(long loanId) => _movements.TryGetValue(loanId, out List<LoanMovement> m) ? m : new List<LoanMovement>();
            public List<LoanRepayment> Repayments(long loanId) => _repayments.TryGetValue(loanId, out List<LoanRepayment> r) ? r : new List<LoanRepayment>();
            public IReadOnlyCollection<int> Issued(long employeeId) => _issued.TryGetValue(employeeId, out IReadOnlyCollection<int> p) ? p : NoPeriods;
        }

        /// <summary>
        /// 1.50.0 — the month in three figures and one table, from the ledger only. Granted = the
        /// « Granted » and « Adjusted » lines written during the month; repaid = what the month's
        /// payslips withheld (net of undone ones) + what was repaid by hand for the month + what an
        /// end-of-service amount took that month; owed = every loan's balance today. Each figure is
        /// the total of its column over every employee concerned.
        /// </summary>
        public LoanMonthReport BuildMonthReport(long companyId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Company company = uow.Companies.GetById(companyId);
                var names = uow.Employees.GetByCompany(companyId)
                    .ToDictionary(e => e.Id, e => (e.LastNameFr + " " + e.FirstNameFr).Trim());
                var report = new LoanMonthReport
                {
                    CompanyId = companyId,
                    CompanyName = company?.NameFr,
                    CompanyNameAr = company?.NameAr,
                    Year = year,
                    Month = month,
                    AsOf = DateTime.Today
                };

                var rows = new Dictionary<long, LoanMonthReportRow>();
                // 1.73.0 SPEED: the company's movements, repayments and issued months in one read each (were three
                // reads per loan); same loans (same company / not-removed filter), same order.
                CompanyLedger ledger = CompanyLedger.Read(uow, companyId);
                foreach (Loan loan in uow.Loans.GetByCompany(companyId))
                {
                    List<LoanMovement> movements = ledger.Movements(loan.Id).ToList();
                    decimal granted = 0m, onPayslips = 0m, byHand = 0m, atExit = 0m;
                    foreach (LoanMovement m in movements)
                    {
                        bool period = m.Year == year && m.Month == month;
                        switch (m.Kind)
                        {
                            case LoanMovementKind.Granted:
                            case LoanMovementKind.Adjusted:
                                // 1.65.0 (owner's decision): counted in the month of its FIRST DEDUCTION, not the day it was typed.
                                if (loan.StartYear == year && loan.StartMonth == month) granted += m.Amount;
                                break;
                            case LoanMovementKind.Deducted: if (period) onPayslips += m.Amount; break;
                            case LoanMovementKind.Reversed: if (period) onPayslips -= m.Amount; break;
                            case LoanMovementKind.ManualRepayment: if (period) byHand += m.Amount; break;
                            case LoanMovementKind.ManualRemoved: if (period) byHand -= m.Amount; break;
                            case LoanMovementKind.ExitSettlement: if (period) atExit += m.Amount; break;
                        }
                    }

                    decimal owed = Math.Max(0m, LoanLedgerMath.Totals(movements).Remaining);
                    if (granted == 0m && onPayslips == 0m && byHand == 0m && atExit == 0m && owed == 0m) continue;

                    report.GrantedThisMonth += granted;
                    report.RepaidOnPayslips += onPayslips;
                    report.RepaidByHand += byHand;
                    report.RepaidAtExit += atExit;
                    report.OwedToday += owed;

                    if (!rows.TryGetValue(loan.EmployeeId, out LoanMonthReportRow row))
                    {
                        names.TryGetValue(loan.EmployeeId, out string name);
                        row = new LoanMonthReportRow { EmployeeId = loan.EmployeeId, EmployeeName = name ?? ("#" + loan.EmployeeId) };
                        rows[loan.EmployeeId] = row;
                    }

                    row.Granted += granted;
                    row.Repaid += onPayslips + byHand + atExit;
                    row.Owed += owed;

                    // The next instalment: the earliest month any of the employee's loans asks.
                    if (owed > 0m && loan.Status == LoanStatus.Active)
                    {
                        IReadOnlyCollection<int> issued = ledger.Issued(loan.EmployeeId);
                        LoanSummary s = Summarise(loan, ledger.Movements(loan.Id).ToList(), ledger.Repayments(loan.Id).ToList(), issued);
                        if (s.NextYear.HasValue && s.NextMonth.HasValue)
                        {
                            decimal amount = Math.Min(loan.MonthlyInstallment + Math.Max(0m, s.Carry), owed);
                            int p = Period(s.NextYear.Value, s.NextMonth.Value);
                            int? current = row.NextYear.HasValue ? Period(row.NextYear.Value, row.NextMonth.Value) : (int?)null;
                            if (!current.HasValue || p < current.Value) { row.NextYear = s.NextYear; row.NextMonth = s.NextMonth; row.NextAmount = amount; }
                            else if (p == current.Value) row.NextAmount += amount;
                        }
                    }
                }

                report.Rows = rows.Values.OrderBy(r => r.EmployeeName, StringComparer.CurrentCulture).ToList();
                return report;
            }
        }

        // ===================================================================== the rollback guard (1.51.0)

        /// <summary>
        /// The loan ledger (0048) is written only by 1.49+. A customer who goes back to an older program
        /// without restoring the pre-update backup keeps working: that program records its payslip
        /// deductions, hand repayments, payslip cancellations, new loans, amount changes and
        /// cancellations in the repayment rows and the loan rows only. Back on this version, the ledger
        /// would ignore them - the balance would be too high and the instalments taken a second time.
        ///
        /// This compares, loan by loan and month by month, what the rows say with what the ledger says,
        /// and adds ONLY the missing ledger lines (never removes one): a Granted line for a loan the old
        /// program created, an Adjusted line for an amount it changed, Deducted/Reversed for payslip
        /// deductions and their cancellations, ManualRepayment/ManualRemoved for hand repayments, and a
        /// Cancelled line for a loan it cancelled. Data written by this version is always in line, so
        /// nothing is added for it. Idempotent: a second run finds nothing.
        /// </summary>
        public LedgerRepairResult RepairLedger(bool apply, long? employeeId = null)
        {
            var result = new LedgerRepairResult { Applied = apply };
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                var loans = new List<Loan>();
                if (employeeId.HasValue)
                {
                    loans.AddRange(uow.Loans.GetByEmployee(employeeId.Value));
                }
                else
                {
                    foreach (Company c in uow.Companies.GetAll()) loans.AddRange(uow.Loans.GetByCompany(c.Id));
                }

                var pending = new Dictionary<long, List<LoanMovement>>();
                var pendingMovements = new Dictionary<long, List<LoanMovement>>();
                if (apply) uow.BeginTransaction();
                try
                {
                    foreach (Loan loan in loans.Where(l => !l.IsDeleted).GroupBy(l => l.Id).Select(g => g.First()))
                    {
                        List<LoanMovement> movements = uow.Loans.GetMovements(loan.Id).ToList();
                        List<LoanRepayment> repayments = uow.Loans.GetRepayments(loan.Id).ToList(); // live rows
                        var fixes = new List<LoanMovement>();

                        // 1. a loan the old program created: its Granted line
                        if (!movements.Any(m => m.Kind == LoanMovementKind.Granted))
                            fixes.Add(Fix(loan, LoanMovementKind.Granted, loan.StartYear, loan.StartMonth, loan.Principal, null, "Prêt saisi avec une ancienne version"));

                        // 2. an amount the old program changed
                        decimal granted = movements.Where(m => m.Kind == LoanMovementKind.Granted || m.Kind == LoanMovementKind.Adjusted).Sum(m => m.Amount)
                                          + fixes.Where(m => m.Kind == LoanMovementKind.Granted).Sum(m => m.Amount);
                        if (loan.Principal != granted)
                            fixes.Add(Fix(loan, LoanMovementKind.Adjusted, null, null, loan.Principal - granted, null, "Montant modifié avec une ancienne version"));

                        // 3. month by month: payslip deductions and hand repayments
                        var periods = new HashSet<int>(repayments.Select(r => Period(r.Year, r.Month)));
                        foreach (LoanMovement m in movements.Where(x => x.Year.HasValue && x.Month.HasValue
                                     && (x.Kind == LoanMovementKind.Deducted || x.Kind == LoanMovementKind.Reversed
                                         || x.Kind == LoanMovementKind.ManualRepayment || x.Kind == LoanMovementKind.ManualRemoved)))
                            periods.Add(Period(m.Year.Value, m.Month.Value));

                        foreach (int p in periods.OrderBy(x => x))
                        {
                            int y = p / 12, mo = p % 12 + 1;
                            List<LoanMovement> inPeriod = movements.Where(x => x.Year == y && x.Month == mo).ToList();
                            decimal payrollLedger = inPeriod.Where(x => x.Kind == LoanMovementKind.Deducted && !LoanLedgerMath.IsUnrecordedPayslipDeduction(x)).Sum(x => x.Amount)
                                                  - inPeriod.Where(x => x.Kind == LoanMovementKind.Reversed && !IsUnrecordedReversal(x)).Sum(x => x.Amount);
                            decimal handLedger = inPeriod.Where(x => x.Kind == LoanMovementKind.ManualRepayment).Sum(x => x.Amount)
                                               - inPeriod.Where(x => x.Kind == LoanMovementKind.ManualRemoved).Sum(x => x.Amount);
                            LoanRepayment row = repayments.FirstOrDefault(r => Period(r.Year, r.Month) == p);
                            decimal payrollRows = row != null && !row.IsManual ? row.Amount : 0m;
                            decimal handRows = row != null && row.IsManual ? row.Amount : 0m;

                            if (payrollRows > payrollLedger)
                                fixes.Add(Fix(loan, LoanMovementKind.Deducted, y, mo, payrollRows - payrollLedger, row?.PayslipId, "Retenue faite avec une ancienne version (" + mo.ToString("00") + "/" + y + ")"));
                            else if (payrollRows < payrollLedger)
                                fixes.Add(Fix(loan, LoanMovementKind.Reversed, y, mo, payrollLedger - payrollRows, null, "Retenue annulée avec une ancienne version (" + mo.ToString("00") + "/" + y + ")"));

                            if (handRows > handLedger)
                                fixes.Add(Fix(loan, LoanMovementKind.ManualRepayment, y, mo, handRows - handLedger, null, "Remboursé à la main avec une ancienne version (" + mo.ToString("00") + "/" + y + ")"));
                            else if (handRows < handLedger)
                                fixes.Add(Fix(loan, LoanMovementKind.ManualRemoved, y, mo, handLedger - handRows, null, "Remboursement à la main retiré avec une ancienne version (" + mo.ToString("00") + "/" + y + ")"));
                        }

                        // 4. a loan the old program cancelled: the rest is written off
                        if (loan.Status == LoanStatus.Cancelled && !movements.Any(m => m.Kind == LoanMovementKind.Cancelled))
                        {
                            decimal rest = LoanLedgerMath.Totals(movements.Concat(fixes)).Remaining;
                            if (rest > 0m) fixes.Add(Fix(loan, LoanMovementKind.Cancelled, null, null, rest, null, "Prêt annulé avec une ancienne version"));
                        }

                        pending[loan.Id] = fixes;
                        pendingMovements[loan.Id] = movements;
                    }

                    // 5. what an older program withheld on its payslips AFTER the upgrade without recording it
                    //    on the loan (the month was already repaid by hand, for instance): the payslip says
                    //    the worker paid it, so it is credited - from the payslip, never twice.
                    DateTime? ledgerStart = uow.Loans.GetLedgerStartUtc();
                    if (ledgerStart.HasValue)
                    {
                        foreach (IGrouping<long, Loan> byEmployee in loans.Where(l => !l.IsDeleted).GroupBy(l => l.EmployeeId))
                        {
                            // 1.64.0 (speed): the employee's payslip lines in one read, not one read per payslip.
                            IReadOnlyDictionary<long, List<PayrollDetail>> slipLines = uow.PayrollDetails.GetByEmployee(byEmployee.Key);
                            foreach (Payslip p in uow.Payslips.GetByEmployee(byEmployee.Key).Where(x => x.Status == PayslipStatus.Active && x.CreatedAtUtc > ledgerStart.Value))
                            {
                                decimal onSlip = (slipLines.TryGetValue(p.Id, out List<PayrollDetail> own) ? own : new List<PayrollDetail>())
                                    .Where(d => d.ElementType == ElementType.Deduction && LoanLines.IsRecovery(d.LabelFr)).Sum(d => d.Amount);
                                if (onSlip <= 0m) continue;
                                PayrollRun run = uow.PayrollRuns.GetById(p.RunId);
                                if (run == null) continue;
                                var all = byEmployee.SelectMany(l => pendingMovements[l.Id].Concat(pending[l.Id])).ToList();
                                // 1.49+ always links its payslips to the ledger: such a payslip is left alone.
                                if (all.Any(m => m.PayslipId == p.Id && !pending.Values.Any(f => f.Contains(m))) ) continue;
                                // What is already recorded for this employee and this month (one live payslip per
                                // employee and month) - linked to the payslip or not, so a deduction recorded
                                // without its payslip link is never credited twice.
                                decimal credited = all.Where(m => m.Year == run.PeriodYear && m.Month == run.PeriodMonth && m.Kind == LoanMovementKind.Deducted).Sum(m => m.Amount)
                                                 - all.Where(m => m.Year == run.PeriodYear && m.Month == run.PeriodMonth && m.Kind == LoanMovementKind.Reversed).Sum(m => m.Amount);
                                decimal extra = onSlip - credited;
                                foreach (Loan l in OldestFirst(byEmployee).Where(x => Period(run.PeriodYear, run.PeriodMonth) >= Period(x.StartYear, x.StartMonth)))
                                {
                                    if (extra <= 0m) break;
                                    decimal room = LoanLedgerMath.Totals(pendingMovements[l.Id].Concat(pending[l.Id])).Remaining;
                                    decimal take = Math.Min(extra, Math.Max(0m, room));
                                    if (take <= 0m) continue;
                                    LoanMovement f = Fix(l, LoanMovementKind.Deducted, run.PeriodYear, run.PeriodMonth, take, p.Id,
                                        LoanLedgerMath.UnrecordedPayslipNote + " (" + run.PeriodMonth.ToString("00") + "/" + run.PeriodYear + ")");
                                    f.Note = LoanLedgerMath.UnrecordedPayslipNote + " (" + run.PeriodMonth.ToString("00") + "/" + run.PeriodYear + ") — remis à jour automatiquement";
                                    pending[l.Id].Add(f);
                                    extra -= take;
                                }
                            }
                        }
                    }

                    foreach (Loan loan in loans.Where(l => !l.IsDeleted).GroupBy(l => l.Id).Select(g => g.First()))
                    {
                        List<LoanMovement> fixes = pending[loan.Id];
                        List<LoanMovement> movements = pendingMovements[loan.Id];
                        if (fixes.Count == 0) continue;
                        decimal owedBefore = Math.Max(0m, LoanLedgerMath.Totals(movements).Remaining);
                        decimal after = Math.Max(0m, LoanLedgerMath.Totals(movements.Concat(fixes)).Remaining);
                        result.LoansConcerned++;
                        result.Fixes += fixes.Count;
                        result.OwedBefore += owedBefore;
                        result.OwedAfter += after;
                        foreach (LoanMovement f in fixes)
                            result.Lines.Add("Prêt #" + loan.Id + " : " + f.Kind + " " + Money(f.Amount) + " — " + f.Note);

                        if (!apply) continue;
                        decimal running = LoanLedgerMath.Totals(movements).Remaining;
                        foreach (LoanMovement f in fixes)
                        {
                            running += LoanLedgerMath.Effect(f);
                            f.BalanceAfter = running;
                            uow.Loans.InsertMovement(f);
                        }
                    }

                    if (apply) uow.Commit();
                }
                catch
                {
                    if (apply) uow.Rollback();
                    throw;
                }
            }

            if (apply && result.Fixes > 0)
                Audit.Record("Loan", 0, AuditAction.Updated,
                    "Prêts remis à jour après l'usage d'une ancienne version : " + result.Fixes + " ligne(s), " + result.LoansConcerned + " prêt(s)",
                    Money(result.OwedBefore), Money(result.OwedAfter));
            return result;
        }

        private int _ledgerHeld;

        public IDisposable HoldLedgerInLine()
        {
            if (System.Threading.Volatile.Read(ref _ledgerHeld) == 0) EnsureLedgerInLine();
            System.Threading.Interlocked.Increment(ref _ledgerHeld);
            return new LedgerHold(this);
        }

        private sealed class LedgerHold : IDisposable
        {
            private LoanService _owner;
            public LedgerHold(LoanService owner) { _owner = owner; }
            public void Dispose()
            {
                LoanService o = System.Threading.Interlocked.Exchange(ref _owner, null);
                if (o != null) System.Threading.Interlocked.Decrement(ref o._ledgerHeld);
            }
        }

        /// <summary>Checks, and repairs only when something is missing (1.51.0).</summary>
        /// <summary>1.54.0: an online user's copy is checked on the administrator's PC, never on his own.</summary>
        public bool LedgerCheckedElsewhere { get; set; }

        public LedgerRepairResult EnsureLedgerInLine(long? employeeId = null)
        {
            if (LedgerCheckedElsewhere) return new LedgerRepairResult();
            // 1.64.0 (speed): the whole ledger was just checked by HoldLedgerInLine (a payroll run or plan).
            if (employeeId.HasValue && System.Threading.Volatile.Read(ref _ledgerHeld) > 0) return new LedgerRepairResult();
            LedgerRepairResult check = RepairLedger(false, employeeId);
            return check.Fixes > 0 ? RepairLedger(true, employeeId) : check;
        }

        private static bool IsUnrecordedReversal(LoanMovement m) =>
            m != null && m.Kind == LoanMovementKind.Reversed && m.Note != null && m.Note.StartsWith("Bulletin d'une ancienne version supprimé", StringComparison.Ordinal);

        private static LoanMovement Fix(Loan loan, LoanMovementKind kind, int? year, int? month, decimal amount, long? payslipId, string note) =>
            new LoanMovement
            {
                LoanId = loan.Id,
                EmployeeId = loan.EmployeeId,
                Kind = kind,
                Year = year,
                Month = month,
                Amount = amount,
                PayslipId = payslipId,
                Note = note + " — remis à jour automatiquement"
            };

        public LoanPortfolio GetActivePortfolio(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Loans.GetActivePortfolio(companyId);
            }
        }

        public LoanLedgerReport BuildLedger(long companyId, long? employeeId, int fromYear, int fromMonth, int toYear, int toMonth)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Company company = uow.Companies.GetById(companyId);
                var names = uow.Employees.GetByCompany(companyId)
                    .ToDictionary(e => e.Id, e => (e.LastNameFr + " " + e.FirstNameFr).Trim());

                int from = Period(fromYear, fromMonth);
                int to = Period(toYear, toMonth);

                var report = new LoanLedgerReport
                {
                    CompanyId = companyId,
                    CompanyName = company?.NameFr,
                    EmployeeName = employeeId.HasValue && names.TryGetValue(employeeId.Value, out string en) ? en : null,
                    FromYear = fromYear,
                    FromMonth = fromMonth,
                    ToYear = toYear,
                    ToMonth = toMonth
                };

                IEnumerable<Loan> loans = employeeId.HasValue
                    ? uow.Loans.GetByEmployee(employeeId.Value)
                    : uow.Loans.GetByCompany(companyId);

                var issuedCache = new Dictionary<long, IReadOnlyCollection<int>>();
                var lines = new List<LoanLedgerLine>();

                foreach (Loan loan in loans)
                {
                    // Company isolation: an employee-scoped query must still belong to this company.
                    if (!names.ContainsKey(loan.EmployeeId)) continue;

                    // Not yet granted by the end of the window — nothing to report.
                    if (Period(loan.StartYear, loan.StartMonth) > to) continue;

                    List<LoanMovement> movements = uow.Loans.GetMovements(loan.Id).ToList();
                    LoanLedgerTotals totals = LoanLedgerMath.Totals(movements);
                    decimal recoveredInPeriod = LoanLedgerMath.Totals(movements.Where(m =>
                    {
                        if (!m.Year.HasValue || !m.Month.HasValue) return false;
                        int p = Period(m.Year.Value, m.Month.Value);
                        return p >= from && p <= to
                            && (m.Kind == LoanMovementKind.Deducted || m.Kind == LoanMovementKind.Reversed
                                || m.Kind == LoanMovementKind.ManualRepayment || m.Kind == LoanMovementKind.ManualRemoved);
                    })).Recovered;
                    decimal outstanding = Math.Max(0m, totals.Remaining);

                    bool grantedInWindow = Period(loan.StartYear, loan.StartMonth) >= from;
                    bool relevant = outstanding > 0m || recoveredInPeriod > 0m || grantedInWindow;
                    if (!relevant) continue;

                    if (!issuedCache.TryGetValue(loan.EmployeeId, out IReadOnlyCollection<int> issued))
                    {
                        issued = uow.Loans.GetIssuedPeriods(loan.EmployeeId);
                        issuedCache[loan.EmployeeId] = issued;
                    }

                    int missed = MissedInstallments(loan, uow.Loans.GetRepayments(loan.Id).ToList(), outstanding, issued);
                    names.TryGetValue(loan.EmployeeId, out string name);

                    lines.Add(new LoanLedgerLine
                    {
                        LoanId = loan.Id,
                        EmployeeName = name,
                        Type = loan.Type,
                        Status = loan.Status,
                        Lent = totals.Granted,
                        RecoveredInPeriod = recoveredInPeriod,
                        RecoveredTotal = totals.Recovered,
                        Remaining = outstanding,
                        IsLate = missed > 0,
                        MissedInstallments = missed
                    });
                }

                // Stable, readable order: late first, then by employee, then newest loan.
                report.Lines = lines
                    .OrderByDescending(l => l.IsLate)
                    .ThenBy(l => l.EmployeeName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenByDescending(l => l.LoanId)
                    .ToList();

                report.TotalLent = lines.Sum(l => l.Lent);
                report.TotalRecoveredInPeriod = lines.Sum(l => l.RecoveredInPeriod);
                report.TotalRecovered = lines.Sum(l => l.RecoveredTotal);
                report.TotalRemaining = lines.Sum(l => l.Remaining);
                report.LateCount = lines.Count(l => l.IsLate);

                return report;
            }
        }

        public IReadOnlyList<LoanRepayment> GetRepayments(long loanId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Loans.GetRepayments(loanId).ToList();
            }
        }

        public IReadOnlyList<LoanMovement> GetMovements(long loanId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Loans.GetMovements(loanId).ToList();
            }
        }

        // ===================================================================== repaid by hand

        public Result AddManualRepayment(long loanId, int year, int month, decimal amount)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            if (amount <= 0m)
            {
                return Result.Fail("Le montant doit être positif.", "Loan_RepaymentInvalid");
            }

            if (month < 1 || month > 12)
            {
                return Result.Fail("Mois invalide.", "Loan_RepaymentMonthInvalid");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Loan loan = uow.Loans.GetById(loanId);
                if (loan == null)
                {
                    return Result.Fail("Prêt introuvable.", "Loan_NotFound");
                }

                if (uow.Loans.GetRepayment(loanId, year, month) != null)
                {
                    return Result.Fail("Un remboursement existe déjà pour cette période.", "Loan_RepaymentExists");
                }

                decimal outstanding = Remaining(uow, loanId);
                if (amount > outstanding)
                {
                    return Result.Fail(
                        "Le montant dépasse le solde restant dû.", "Loan_RepaymentExceedsBalance");
                }

                uow.BeginTransaction();
                try
                {
                    uow.Loans.InsertRepayment(new LoanRepayment
                    {
                        LoanId = loanId,
                        Year = year,
                        Month = month,
                        Amount = amount,
                        IsManual = true
                    });
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = loanId,
                        EmployeeId = loan.EmployeeId,
                        Kind = LoanMovementKind.ManualRepayment,
                        Year = year,
                        Month = month,
                        Amount = amount,
                        BalanceAfter = outstanding - amount,
                        Note = "Remboursé à la main : rien ne sera retenu sur la paie de " + month.ToString("00") + "/" + year
                    });

                    ReconcileStatus(uow, loanId);
                    uow.Commit();
                    Audit.Record("Loan", loanId, AuditAction.Updated, "Remboursement manuel ajouté (" + month.ToString("00") + "/" + year + ")", null, amount.ToString(Inv));
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        /// <summary>
        /// 1.50.0 — the employer postpones (or no longer postpones) ONE month's instalment of one loan.
        /// A postponed month asks nothing of the payslip; the amount is carried to the next month and
        /// shown in the schedule, on the payslip and on the profile. Recorded in the loan's ledger,
        /// never lost: undoing it writes the opposite line. A month already withheld or repaid by hand
        /// cannot be postponed. No change when the month is already in the asked state.
        /// </summary>
        public Result SetDeferral(long loanId, int year, int month, bool deferred)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            if (month < 1 || month > 12) return Result.Fail("Mois invalide.", "Loan_RepaymentMonthInvalid");

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Loan loan = uow.Loans.GetById(loanId);
                if (loan == null) return Result.Fail("Prêt introuvable.", "Loan_NotFound");

                List<LoanMovement> movements = uow.Loans.GetMovements(loanId).ToList();
                bool now = LoanLedgerMath.IsDeferred(movements, year, month);
                if (now == deferred) return Result.Ok();

                if (uow.Loans.GetRepayment(loanId, year, month) != null)
                    return Result.Fail("Cette échéance est déjà retenue ou remboursée pour ce mois : elle ne peut plus être reportée.", "Loan_DeferralAlreadyPaid");

                LoanLedgerTotals totals = LoanLedgerMath.Totals(movements);
                decimal amount;
                if (deferred)
                {
                    if (loan.Status != LoanStatus.Active || totals.Remaining <= 0m || Period(year, month) < Period(loan.StartYear, loan.StartMonth))
                        return Result.Fail("Rien n'est dû ce mois-ci sur ce prêt.", "Loan_DeferralNothingDue");
                    decimal carry = Math.Max(0m, totals.Postponed);
                    amount = Math.Min(loan.MonthlyInstallment + carry, totals.Remaining) - carry;
                    if (amount < 0m) amount = 0m;
                }
                else
                {
                    amount = -LoanLedgerMath.DeferredFor(movements, year, month);
                }

                uow.BeginTransaction();
                try
                {
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = loanId,
                        EmployeeId = loan.EmployeeId,
                        Kind = LoanMovementKind.Postponed,
                        Year = year,
                        Month = month,
                        Amount = amount,
                        BalanceAfter = totals.Remaining,
                        Note = (deferred ? LoanLedgerMath.DeferralNote : LoanLedgerMath.DeferralUndoNote)
                            + " : " + month.ToString("00") + "/" + year + ", " + Money(Math.Abs(amount)) + " DA"
                    });
                    uow.Commit();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }

                Audit.Record("Loan", loanId, AuditAction.Updated,
                    (deferred ? "Échéance reportée au mois suivant (" : "Report annulé (") + month.ToString("00") + "/" + year + ")",
                    null, amount.ToString(Inv));
                return Result.Ok();
            }
        }

        /// <summary>
        /// Only a repayment made BY HAND can be removed here. A deduction withheld on a payslip is
        /// part of that payslip: removing it from the loan alone would make the program take the
        /// same instalment a second time. It is undone by correcting or deleting the payslip.
        /// </summary>
        public Result RemoveRepayment(long repaymentId)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                LoanRepayment repayment = uow.Loans.GetRepaymentById(repaymentId);
                if (repayment == null)
                {
                    return Result.Ok();
                }

                if (!repayment.IsManual)
                {
                    return Result.Fail(
                        "Ce remboursement a été retenu sur le bulletin de " + repayment.Month.ToString("00") + "/" + repayment.Year + ". "
                        + "Il ne peut pas être supprimé ici, sinon la même mensualité serait retenue une deuxième fois. "
                        + "Pour l'annuler, corrigez ou supprimez ce bulletin dans l'Archive.",
                        "Loan_RepaymentOnPayslip");
                }

                Loan loan = uow.Loans.GetById(repayment.LoanId);
                uow.BeginTransaction();
                try
                {
                    uow.Loans.SoftDeleteRepayment(repaymentId);
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = repayment.LoanId,
                        EmployeeId = loan?.EmployeeId ?? 0,
                        Kind = LoanMovementKind.ManualRemoved,
                        Year = repayment.Year,
                        Month = repayment.Month,
                        Amount = repayment.Amount,
                        BalanceAfter = Remaining(uow, repayment.LoanId) + repayment.Amount,
                        Note = "Remboursement manuel supprimé"
                    });
                    ReconcileStatus(uow, repayment.LoanId);
                    uow.Commit();
                    Audit.Record("Loan", repayment.LoanId, AuditAction.Updated, "Remboursement supprimé", repayment.Amount.ToString(Inv), null);
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        // ===================================================================== what a month owes

        public decimal GetMonthlyDeduction(long employeeId, int year, int month) => MonthlyDeduction(employeeId, year, month, null);

        /// <summary>The part of <see cref="GetMonthlyDeduction"/> that recovers ADVANCES on salary
        /// (printed « Retenue sur avance »); the rest recovers loans (« Remboursement prêt »).</summary>
        public decimal GetMonthlyAdvanceDeduction(long employeeId, int year, int month) => MonthlyDeduction(employeeId, year, month, LoanType.Advance);

        private decimal MonthlyDeduction(long employeeId, int year, int month, LoanType? onlyType)
        {
            return GetMonthlyDue(employeeId, year, month)
                .Where(d => !onlyType.HasValue || d.Type == onlyType.Value)
                .Sum(d => d.Due);
        }

        public IReadOnlyList<LoanDue> GetMonthlyDue(long employeeId, int year, int month)
        {
            // 1.51.0: never compute a month from a ledger an older program left behind.
            EnsureLedgerInLine(employeeId);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return Dues(uow, employeeId, year, month, includeRecorded: true);
            }
        }

        /// <summary>
        /// What each loan asks of the period. A period already recorded keeps its exact amount (a
        /// reprint is reproducible) — EXCEPT a month repaid by hand, which asks nothing of the
        /// payslip (the employee already paid it). An open period asks the instalment plus any
        /// carry from a month where the net could not take it all, capped at what is still owed.
        /// </summary>
        private static List<LoanDue> Dues(IUnitOfWork uow, long employeeId, int year, int month, bool includeRecorded)
        {
            var result = new List<LoanDue>();
            int period = Period(year, month);
            foreach (Loan loan in OldestFirst(uow.Loans.GetByEmployee(employeeId)))
            {
                List<LoanMovement> movements = uow.Loans.GetMovements(loan.Id).ToList();
                LoanLedgerTotals totals = LoanLedgerMath.Totals(movements);
                LoanRepayment existing = uow.Loans.GetRepayment(loan.Id, year, month);
                if (existing != null)
                {
                    if (!includeRecorded) continue;
                    result.Add(new LoanDue
                    {
                        LoanId = loan.Id,
                        EmployeeId = loan.EmployeeId,
                        Type = loan.Type,
                        Installment = loan.MonthlyInstallment,
                        Due = existing.IsManual ? 0m : existing.Amount,
                        WouldBeDue = existing.IsManual ? 0m : existing.Amount,
                        Outstanding = Math.Max(0m, totals.Remaining),
                        RepaidByHand = existing.IsManual,
                        InstallmentNo = CountDeductionPeriods(uow, loan.Id, period),
                        InstallmentCount = CountDeductionPeriods(uow, loan.Id, period) + LoanLedgerMath.InstallmentsLeft(Math.Max(0m, totals.Remaining), loan.MonthlyInstallment)
                    });
                    continue;
                }

                if (loan.Status != LoanStatus.Active) continue;
                if (period < Period(loan.StartYear, loan.StartMonth)) continue;

                decimal outstanding = totals.Remaining;
                if (outstanding <= 0m) continue;

                int no = CountDeductionPeriods(uow, loan.Id, period - 1) + 1;
                int count = no - 1 + LoanLedgerMath.InstallmentsLeft(outstanding, loan.MonthlyInstallment);

                // 1.50.0: the employer postponed this month's instalment - the month asks nothing and the
                // amount goes with the carry to the next month (its own postponement is not a carry yet).
                if (LoanLedgerMath.IsDeferred(movements, year, month))
                {
                    decimal deferred = LoanLedgerMath.DeferredFor(movements, year, month);
                    decimal carryBefore = Math.Max(0m, totals.Postponed - deferred);
                    result.Add(new LoanDue
                    {
                        LoanId = loan.Id,
                        EmployeeId = loan.EmployeeId,
                        Type = loan.Type,
                        Installment = loan.MonthlyInstallment,
                        Carry = 0m,
                        Due = 0m,
                        WouldBeDue = Math.Min(loan.MonthlyInstallment + carryBefore, outstanding),
                        Outstanding = outstanding,
                        InstallmentNo = no,
                        InstallmentCount = count,
                        Deferred = true
                    });
                    continue;
                }

                decimal carry = Math.Max(0m, totals.Postponed);
                decimal due = Math.Min(loan.MonthlyInstallment + carry, outstanding);
                result.Add(new LoanDue
                {
                    LoanId = loan.Id,
                    EmployeeId = loan.EmployeeId,
                    Type = loan.Type,
                    Installment = loan.MonthlyInstallment,
                    Carry = carry,
                    Due = due,
                    WouldBeDue = due,
                    Outstanding = outstanding,
                    InstallmentNo = no,
                    InstallmentCount = count
                });
            }

            return result;
        }

        // ===================================================================== payroll recording

        [OptiPaie.Core.Security.WriteGuardExempt("Internal payroll-pipeline write: invoked only by the guarded payroll run (RunPayroll) when persisting loan deductions, never as a standalone user action.")]
        public Result<decimal> RecordPayrollDeductions(long employeeId, int year, int month)
        {
            // No explicit amount → each active loan recovers its theoretical instalment (batch path,
            // where the recovery line is never edited so theoretical == actually withheld).
            return Record(employeeId, year, month, null, null, null);
        }

        [OptiPaie.Core.Security.WriteGuardExempt("Internal payroll-pipeline write: invoked only by the guarded payroll run (RunPayroll) when persisting loan deductions, never as a standalone user action.")]
        public Result<decimal> RecordPayrollDeductions(long employeeId, int year, int month, decimal actualWithheld)
        {
            return Record(employeeId, year, month, null, actualWithheld, null);
        }

        [OptiPaie.Core.Security.WriteGuardExempt("Internal payroll-pipeline write: invoked only by the guarded payroll run (RunPayroll) when persisting loan deductions, never as a standalone user action.")]
        public Result<decimal> RecordPayrollDeductions(long employeeId, int year, int month, decimal actualWithheld, long payslipId)
        {
            return Record(employeeId, year, month, null, actualWithheld, payslipId > 0 ? (long?)payslipId : null);
        }

        /// <summary>
        /// Records the period's recovery when the payslip carries an ADVANCE line and/or a LOAN line:
        /// each amount is credited to its own kind first. Idempotent: a period already recorded
        /// (normally inside the payslip's own transaction) is never recorded again.
        /// </summary>
        [OptiPaie.Core.Security.WriteGuardExempt("Internal payroll-pipeline write: invoked only by the guarded payroll run (RunPayroll) when persisting loan deductions, never as a standalone user action.")]
        public Result<decimal> RecordPayrollDeductionsByKind(long employeeId, int year, int month, decimal loanWithheld, decimal advanceWithheld, long payslipId)
        {
            return Record(employeeId, year, month, Math.Max(0m, advanceWithheld), Math.Max(0m, loanWithheld), payslipId > 0 ? (long?)payslipId : null);
        }

        private Result<decimal> Record(long employeeId, int year, int month, decimal? advancePot, decimal? loanPot, long? payslipId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.BeginTransaction();
                try
                {
                    decimal total = Allocate(uow, employeeId, year, month, advancePot, loanPot, payslipId);
                    uow.Commit();
                    return Result.Ok(total);
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        /// <summary>Inside the payslip's own transaction (see <see cref="IPayrollLoanRecorder"/>).</summary>
        public decimal RecordForPayslip(IUnitOfWork uow, long employeeId, int year, int month, long payslipId, decimal loanWithheld, decimal advanceWithheld, bool netCapped)
        {
            Guard.AgainstNull(uow, nameof(uow));
            return Allocate(uow, employeeId, year, month, Math.Max(0m, advanceWithheld), Math.Max(0m, loanWithheld), payslipId > 0 ? (long?)payslipId : null, netCapped);
        }

        /// <summary>The same split inside an existing unit of work (payslip correction / restore).</summary>
        public decimal ApplyPayrollRepaymentByKind(IUnitOfWork uow, long employeeId, int year, int month, decimal loanWithheld, decimal advanceWithheld, long payslipId)
        {
            Guard.AgainstNull(uow, nameof(uow));
            return Allocate(uow, employeeId, year, month, Math.Max(0m, advanceWithheld), Math.Max(0m, loanWithheld), payslipId > 0 ? (long?)payslipId : null);
        }

        public void ReversePayrollRepayment(IUnitOfWork uow, long employeeId, int year, int month)
        {
            Guard.AgainstNull(uow, nameof(uow));
            ReverseCore(uow, employeeId, year, month);
        }

        public decimal ApplyPayrollRepayment(IUnitOfWork uow, long employeeId, int year, int month, decimal withheld)
        {
            Guard.AgainstNull(uow, nameof(uow));
            // One amount for every kind (payslips saved before the advance line existed).
            return Allocate(uow, employeeId, year, month, 0m, Math.Max(0m, withheld), null);
        }

        public decimal ApplyPayrollRepayment(IUnitOfWork uow, long employeeId, int year, int month, decimal withheld, long payslipId)
        {
            Guard.AgainstNull(uow, nameof(uow));
            return Allocate(uow, employeeId, year, month, 0m, Math.Max(0m, withheld), payslipId > 0 ? (long?)payslipId : null);
        }

        /// <summary>
        /// Records the period's deduction for each loan still open for it, enlisting in the given
        /// unit of work (no commit). Null pots = every loan takes what it is due (theoretical). Given
        /// pots = exactly what the payslip withheld, allocated oldest loan first:
        ///   1. advances from the advance line, loans from the loan line, each up to what it is due;
        ///   2. what one line has left covers what the other kind is still due (a payslip saved before
        ///      the advance line existed carried both in « Remboursement prêt »);
        ///   3. anything still left (a line typed larger than due) goes to the loans up to what is owed.
        /// A loan that got less than it was due records the rest as POSTPONED (carried to the next
        /// month); a loan that caught up a carry records it as caught up. One deduction per loan and
        /// period, ever — a period already recorded is skipped. Returns the total recorded.
        /// </summary>
        private static decimal Allocate(IUnitOfWork uow, long employeeId, int year, int month, decimal? advancePot, decimal? loanPot, long? payslipId, bool netCapped = false)
        {
            List<LoanDue> dues = Dues(uow, employeeId, year, month, includeRecorded: false);
            if (dues.Count == 0) return 0m;

            var take = dues.ToDictionary(d => d.LoanId, d => 0m);
            bool theoretical = !advancePot.HasValue && !loanPot.HasValue;
            if (theoretical)
            {
                foreach (LoanDue d in dues) take[d.LoanId] = d.Due;
            }
            else
            {
                decimal adv = advancePot ?? 0m;
                decimal lo = loanPot ?? 0m;

                // 1. each kind from its own line
                foreach (LoanDue d in dues)
                {
                    if (d.Type == LoanType.Advance) { decimal a = Math.Min(adv, d.Due); take[d.LoanId] += a; adv -= a; }
                    else { decimal a = Math.Min(lo, d.Due); take[d.LoanId] += a; lo -= a; }
                }

                // 2. what is left of one line covers the other kind's remaining due
                foreach (LoanDue d in dues)
                {
                    decimal need = d.Due - take[d.LoanId];
                    if (need <= 0m) continue;
                    decimal pot = d.Type == LoanType.Advance ? lo : adv;
                    decimal a = Math.Min(pot, need);
                    take[d.LoanId] += a;
                    if (d.Type == LoanType.Advance) lo -= a; else adv -= a;
                }

                // 3. anything still left goes to what is owed (loans first, then advances)
                decimal rest = adv + lo;
                foreach (LoanDue d in dues.OrderBy(x => x.Type == LoanType.Advance ? 1 : 0))
                {
                    if (rest <= 0m) break;
                    decimal room = d.Outstanding - take[d.LoanId];
                    decimal a = Math.Min(rest, room);
                    if (a > 0m) { take[d.LoanId] += a; rest -= a; }
                }
            }

            decimal total = 0m;
            foreach (LoanDue d in dues)
            {
                if (d.Deferred)
                {
                    // 1.50.0: a month the employer postponed - nothing withheld; the payslip gets a
                    // zero-amount marker so its « Prêts et avances » box says what was postponed.
                    if (payslipId.HasValue && !uow.Loans.GetMovements(d.LoanId).Any(m => LoanLedgerMath.IsDeferralMarker(m) && m.PayslipId == payslipId))
                    {
                        uow.Loans.InsertMovement(new LoanMovement
                        {
                            LoanId = d.LoanId,
                            EmployeeId = employeeId,
                            Kind = LoanMovementKind.Postponed,
                            Year = year,
                            Month = month,
                            Amount = 0m,
                            PayslipId = payslipId,
                            BalanceAfter = d.Outstanding,
                            Note = LoanLedgerMath.DeferralPayslipNote + " : " + Money(d.WouldBeDue) + " DA"
                        });
                    }

                    continue;
                }

                Loan loan = uow.Loans.GetById(d.LoanId);
                decimal amount = take[d.LoanId];
                decimal carryAfter = Math.Max(0m, d.Due - amount);
                decimal carryDelta = carryAfter - d.Carry; // + newly postponed, − carry caught up

                if (amount > 0m)
                {
                    uow.Loans.InsertRepayment(new LoanRepayment
                    {
                        LoanId = d.LoanId,
                        Year = year,
                        Month = month,
                        Amount = amount,
                        IsManual = false,
                        PayslipId = payslipId
                    });

                    decimal balanceAfter = d.Outstanding - amount;
                    int no = d.InstallmentNo;
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = d.LoanId,
                        EmployeeId = employeeId,
                        Kind = LoanMovementKind.Deducted,
                        Year = year,
                        Month = month,
                        Amount = amount,
                        PayslipId = payslipId,
                        InstallmentNo = no,
                        InstallmentCount = no + LoanLedgerMath.InstallmentsLeft(balanceAfter, d.Installment),
                        BalanceAfter = balanceAfter,
                        Note = "Retenu sur la paie de " + month.ToString("00") + "/" + year
                    });
                    total += amount;
                }

                // A carry is created only when the CAP limited the net (never because someone removed a
                // line by hand — that month simply stays unpaid and shows as late); a carry is caught up
                // whenever a payslip took it.
                bool record = carryDelta < 0m || (carryDelta > 0m && netCapped);
                if (record && !PostponedAlreadyRecorded(uow, d.LoanId, payslipId, year, month))
                {
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = d.LoanId,
                        EmployeeId = employeeId,
                        Kind = LoanMovementKind.Postponed,
                        Year = year,
                        Month = month,
                        Amount = carryDelta,
                        PayslipId = payslipId,
                        BalanceAfter = d.Outstanding - amount,
                        Note = carryDelta > 0m
                            ? "Net insuffisant : " + Money(carryDelta) + " DA reportés au mois suivant"
                            : "Report rattrapé : " + Money(-carryDelta) + " DA"
                    });
                }

                if (d.Outstanding - amount <= 0m && loan != null && loan.Status == LoanStatus.Active)
                {
                    loan.Status = LoanStatus.Settled;
                    uow.Loans.Update(loan);
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = d.LoanId,
                        EmployeeId = employeeId,
                        Kind = LoanMovementKind.Settled,
                        Year = year,
                        Month = month,
                        Amount = 0m,
                        PayslipId = payslipId,
                        BalanceAfter = 0m,
                        Note = "Entièrement remboursé"
                    });
                }
            }

            return total;
        }

        private static bool PostponedAlreadyRecorded(IUnitOfWork uow, long loanId, long? payslipId, int year, int month)
        {
            // A period's postponement is written once per payslip; an idempotent re-record (the batch's
            // second call after the payslip's own transaction) must not write it again.
            return uow.Loans.GetMovements(loanId).Any(m =>
                m.Kind == LoanMovementKind.Postponed && m.Year == year && m.Month == month
                && m.PayslipId == payslipId && payslipId.HasValue);
        }

        /// <summary>
        /// Undoes the PAYROLL (not by-hand) recovery of each of the employee's loans for the period —
        /// the lock row is released and the ledger gets a « Reversed » movement (and the period's
        /// postponement is undone). Enlists in the given unit of work (no commit).
        /// </summary>
        private static void ReverseCore(IUnitOfWork uow, long employeeId, int year, int month)
        {
            foreach (Loan loan in uow.Loans.GetByEmployee(employeeId).ToList())
            {
                LoanRepayment repayment = uow.Loans.GetRepayment(loan.Id, year, month);
                List<LoanMovement> movements = uow.Loans.GetMovements(loan.Id).ToList();

                // The period's postponement (if any) is undone with its payslip.
                // (A month postponed by the employer stays postponed: its decision is not undone with
                // the payslip - only the payslip's own carry is.)
                decimal postponed = movements
                    .Where(m => m.Kind == LoanMovementKind.Postponed && m.Year == year && m.Month == month && !LoanLedgerMath.IsDeferral(m))
                    .Sum(m => m.Amount);

                // 1.51.0: what was credited from an older program's payslip goes back with that payslip.
                decimal fromSlip = movements.Where(m => LoanLedgerMath.IsUnrecordedPayslipDeduction(m) && m.Year == year && m.Month == month).Sum(m => m.Amount)
                                 - movements.Where(m => IsUnrecordedReversal(m) && m.Year == year && m.Month == month).Sum(m => m.Amount);
                if (fromSlip > 0m)
                {
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = loan.Id,
                        EmployeeId = loan.EmployeeId,
                        Kind = LoanMovementKind.Reversed,
                        Year = year,
                        Month = month,
                        Amount = fromSlip,
                        BalanceAfter = LoanLedgerMath.Totals(movements).Remaining + fromSlip,
                        Note = "Bulletin d'une ancienne version supprimé : retenue annulée"
                    });
                    movements = uow.Loans.GetMovements(loan.Id).ToList();
                }

                if ((repayment == null || repayment.IsManual) && postponed == 0m) { if (fromSlip > 0m) ReconcileStatus(uow, loan.Id); continue; }

                decimal remaining = LoanLedgerMath.Totals(movements).Remaining;
                if (repayment != null && !repayment.IsManual)
                {
                    uow.Loans.SoftDeleteRepayment(repayment.Id);
                    remaining += repayment.Amount;
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = loan.Id,
                        EmployeeId = loan.EmployeeId,
                        Kind = LoanMovementKind.Reversed,
                        Year = year,
                        Month = month,
                        Amount = repayment.Amount,
                        PayslipId = repayment.PayslipId,
                        BalanceAfter = remaining,
                        Note = "Bulletin de " + month.ToString("00") + "/" + year + " supprimé ou corrigé : retenue annulée"
                    });
                }

                if (postponed != 0m)
                {
                    uow.Loans.InsertMovement(new LoanMovement
                    {
                        LoanId = loan.Id,
                        EmployeeId = loan.EmployeeId,
                        Kind = LoanMovementKind.Postponed,
                        Year = year,
                        Month = month,
                        Amount = -postponed,
                        PayslipId = repayment?.PayslipId,
                        BalanceAfter = remaining,
                        Note = "Report du mois annulé avec son bulletin"
                    });
                }

                ReconcileStatus(uow, loan.Id);
            }
        }

        public decimal GetOutstanding(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                decimal total = 0m;
                foreach (Loan loan in uow.Loans.GetByEmployee(employeeId))
                {
                    if (loan.Status == LoanStatus.Cancelled) continue;
                    total += Math.Max(0m, Remaining(uow, loan.Id));
                }

                return total;
            }
        }

        // ===================================================================== schedule & payslip box

        public IReadOnlyList<LoanScheduleLine> GetSchedule(long loanId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Loan loan = uow.Loans.GetById(loanId);
                if (loan == null) return new List<LoanScheduleLine>();
                return BuildSchedule(loan, uow.Loans.GetMovements(loanId).ToList(), uow.Loans.GetRepayments(loanId).ToList(),
                    uow.Loans.GetIssuedPeriods(loan.EmployeeId));
            }
        }

        /// <summary>The schedule from the loan's own ledger and repayments (no read): shared by
        /// <see cref="GetSchedule"/> and <see cref="GetCompanyBook"/> so both give the same lines.</summary>
        private static List<LoanScheduleLine> BuildSchedule(Loan loan, List<LoanMovement> movements, List<LoanRepayment> repayments,
            IReadOnlyCollection<int> issued)
        {
            var lines = new List<LoanScheduleLine>();
            decimal granted = 0m;
            int no = 0;

            // Done months: every period with a live recovery (payslip or by hand).
            foreach (LoanRepayment r in repayments.OrderBy(x => Period(x.Year, x.Month)))
            {
                no++;
                decimal postponed = movements.Where(m => m.Kind == LoanMovementKind.Postponed && m.Year == r.Year && m.Month == r.Month && m.Amount > 0m).Sum(m => m.Amount);
                lines.Add(new LoanScheduleLine { Year = r.Year, Month = r.Month, InstallmentNo = no, Amount = r.Amount, Postponed = postponed, Done = true, ByHand = r.IsManual });
            }

            // 1.50.0: months the employer postponed - shown in their place, nothing withheld.
            var deferredPeriods = new HashSet<int>();
            foreach (LoanMovement m in movements.Where(LoanLedgerMath.IsDeferral))
            {
                if (!m.Year.HasValue || !m.Month.HasValue) continue;
                int p = Period(m.Year.Value, m.Month.Value);
                if (deferredPeriods.Contains(p) || !LoanLedgerMath.IsDeferred(movements, m.Year.Value, m.Month.Value)) continue;
                if (lines.Any(l => Period(l.Year, l.Month) == p)) continue;
                deferredPeriods.Add(p);
                lines.Add(new LoanScheduleLine { Year = m.Year.Value, Month = m.Month.Value, InstallmentNo = 0, Amount = 0m,
                    Postponed = LoanLedgerMath.DeferredFor(movements, m.Year.Value, m.Month.Value), Done = true, Deferred = true });
            }

            lines = lines.OrderBy(l => Period(l.Year, l.Month)).ToList();

            granted = LoanLedgerMath.Totals(movements).Granted;
            decimal running = granted;
            foreach (LoanScheduleLine l in lines) { running -= l.Amount; l.BalanceAfter = running; }

            // To come: from the month after the last recorded one (or the start), month by month.
            LoanLedgerTotals totals = LoanLedgerMath.Totals(movements);
            decimal remaining = totals.Remaining;
            if (loan.Status == LoanStatus.Active && remaining > 0m && loan.MonthlyInstallment > 0m)
            {
                int next = Period(loan.StartYear, loan.StartMonth);
                if (lines.Count > 0) next = Math.Max(next, Period(lines[lines.Count - 1].Year, lines[lines.Count - 1].Month) + 1);
                // Months whose payroll is already issued without a deduction are behind us.
                while ((issued != null && issued.Contains(next)) || deferredPeriods.Contains(next)) next++;

                decimal carry = Math.Max(0m, totals.Postponed);
                int guard = 0;
                while (remaining > 0m && guard++ < 600)
                {
                    decimal amount = Math.Min(loan.MonthlyInstallment + carry, remaining);
                    carry = 0m;
                    remaining -= amount;
                    no++;
                    lines.Add(new LoanScheduleLine { Year = next / 12, Month = next % 12 + 1, InstallmentNo = no, Amount = amount, BalanceAfter = remaining, Done = false });
                    next++;
                }
            }

            return lines;
        }

        public IReadOnlyList<LoanScheduleLine> ProjectSchedule(decimal principal, decimal installment, int startYear, int startMonth)
        {
            var lines = new List<LoanScheduleLine>();
            if (principal <= 0m || installment <= 0m || startMonth < 1 || startMonth > 12) return lines;
            decimal remaining = principal;
            int p = Period(startYear, startMonth);
            int no = 0;
            while (remaining > 0m && no < 600)
            {
                decimal amount = Math.Min(installment, remaining);
                remaining -= amount;
                no++;
                lines.Add(new LoanScheduleLine { Year = p / 12, Month = p % 12 + 1, InstallmentNo = no, Amount = amount, BalanceAfter = remaining });
                p++;
            }

            return lines;
        }

        public IReadOnlyList<PayslipLoanLine> GetPayslipLines(long payslipId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return PayslipLines(uow, payslipId);
            }
        }

        /// <summary>
        /// The « Prêts et avances » box of one payslip, from the ledger: per loan, the instalment
        /// number, what was withheld, what was postponed and what is still owed after it. Payslips
        /// recorded before 0048 (no instalment number) return nothing and print exactly as before.
        /// </summary>
        public static List<PayslipLoanLine> PayslipLines(IUnitOfWork uow, long payslipId)
        {
            var result = new List<PayslipLoanLine>();
            List<LoanMovement> rows = uow.Loans.GetMovementsByPayslip(payslipId).ToList();
            foreach (IGrouping<long, LoanMovement> g in rows.GroupBy(m => m.LoanId))
            {
                // Only what happened after the last undo of this payslip counts (a deleted-then-restored
                // payslip is recorded again under the same id).
                List<LoanMovement> list = g.OrderBy(m => m.Id).ToList();
                int lastUndo = list.FindLastIndex(m => m.Kind == LoanMovementKind.Reversed || (m.Kind == LoanMovementKind.Postponed && m.Amount < 0m && m.Note != null && m.Note.StartsWith("Report du mois annulé", StringComparison.Ordinal)));
                List<LoanMovement> current = list.Skip(lastUndo + 1).ToList();
                LoanMovement deducted = current.LastOrDefault(m => m.Kind == LoanMovementKind.Deducted);
                decimal postponed = current.Where(m => m.Kind == LoanMovementKind.Postponed && m.Amount > 0m).Sum(m => m.Amount);

                // 1.50.0: a month the employer postponed - nothing withheld, the postponed amount shown.
                LoanMovement marker = current.LastOrDefault(LoanLedgerMath.IsDeferralMarker);
                if (deducted == null && marker != null && marker.Year.HasValue && marker.Month.HasValue)
                {
                    List<LoanMovement> all = uow.Loans.GetMovements(g.Key).ToList();
                    if (LoanLedgerMath.IsDeferred(all, marker.Year.Value, marker.Month.Value))
                    {
                        Loan deferredLoan = uow.Loans.GetById(g.Key);
                        decimal carriedBefore = Math.Max(0m, all.Where(m => m.Id < marker.Id).Sum(m => m.Kind == LoanMovementKind.Postponed ? m.Amount : 0m)
                            - LoanLedgerMath.DeferredFor(all, marker.Year.Value, marker.Month.Value));
                        result.Add(new PayslipLoanLine
                        {
                            LoanId = g.Key,
                            Type = deferredLoan?.Type ?? LoanType.Loan,
                            Withheld = 0m,
                            Postponed = LoanLedgerMath.DeferredFor(all, marker.Year.Value, marker.Month.Value) + carriedBefore,
                            BalanceAfter = marker.BalanceAfter,
                            Deferred = true
                        });
                    }

                    continue;
                }

                if (deducted == null && postponed <= 0m) continue;
                if (deducted != null && !deducted.InstallmentNo.HasValue) continue; // history taken over: print as before

                Loan loan = uow.Loans.GetById(g.Key);
                LoanMovement last = current.Last();
                result.Add(new PayslipLoanLine
                {
                    LoanId = g.Key,
                    Type = loan?.Type ?? LoanType.Loan,
                    InstallmentNo = deducted?.InstallmentNo,
                    InstallmentCount = deducted?.InstallmentCount,
                    Withheld = deducted?.Amount ?? 0m,
                    Postponed = postponed,
                    BalanceAfter = deducted?.BalanceAfter ?? last.BalanceAfter
                });
            }

            return result;
        }

        // ===================================================================== the minimum the worker keeps (1.49.0)

        private const string KeyFloorPercent = "Loans.MinimumKeptPercent";
        private const string KeyFloorAmount = "Loans.MinimumKeptAmount";

        private static string Scoped(string key, long companyId) => key + "." + companyId.ToString(Inv);

        public RecoveryFloor GetRecoveryFloor(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return ReadFloor(uow, companyId);
            }
        }

        private static RecoveryFloor ReadFloor(IUnitOfWork uow, long companyId)
        {
            var floor = new RecoveryFloor { IsDefault = true };
            AppSetting pct = uow.AppSettings.Get(Scoped(KeyFloorPercent, companyId));
            if (pct != null && decimal.TryParse(pct.SettingValue, NumberStyles.Number, Inv, out decimal p) && p >= 0m && p < 100m)
            {
                floor.Percent = p;
                floor.IsDefault = false;
            }

            AppSetting amount = uow.AppSettings.Get(Scoped(KeyFloorAmount, companyId));
            if (amount != null && !string.IsNullOrWhiteSpace(amount.SettingValue)
                && decimal.TryParse(amount.SettingValue, NumberStyles.Number, Inv, out decimal a) && a > 0m)
            {
                floor.MinimumAmount = a;
                floor.IsDefault = false;
            }

            return floor;
        }

        public Result SaveRecoveryFloor(long companyId, decimal percent, decimal? minimumAmount)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            if (percent < 0m || percent >= 100m)
                return Result.Fail("Le pourcentage doit être compris entre 0 et 100 (100 exclu).", "Loan_FloorPercentInvalid");
            if (minimumAmount.HasValue && minimumAmount.Value < 0m)
                return Result.Fail("Le plancher en dinars ne peut pas être négatif.", "Loan_FloorAmountInvalid");

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                RecoveryFloor old = ReadFloor(uow, companyId);
                uow.AppSettings.Upsert(Scoped(KeyFloorPercent, companyId), percent.ToString(Inv));
                uow.AppSettings.Upsert(Scoped(KeyFloorAmount, companyId), minimumAmount.HasValue && minimumAmount.Value > 0m ? minimumAmount.Value.ToString(Inv) : string.Empty);
                Audit.Record("LoanSettings", companyId, AuditAction.Updated, "Minimum que l'employé garde toujours",
                    old.Percent.ToString("0.##", Inv) + " % / " + (old.MinimumAmount?.ToString(Inv) ?? "-"),
                    percent.ToString("0.##", Inv) + " % / " + (minimumAmount?.ToString(Inv) ?? "-"));
                return Result.Ok();
            }
        }

        /// <summary>
        /// The worker keeps the larger of « percent of the net » and the floor in dinars, never more
        /// than the net itself and never below 0. Rounded to the centime (an exact third of
        /// 44 236,50 is 14 745,50).
        /// </summary>
        public decimal MinimumKept(long companyId, decimal netBeforeRecovery)
        {
            if (netBeforeRecovery <= 0m) return 0m;
            RecoveryFloor floor = GetRecoveryFloor(companyId);
            decimal keep = Math.Round(netBeforeRecovery * floor.Percent / 100m, 2, MidpointRounding.AwayFromZero);
            if (floor.MinimumAmount.HasValue && floor.MinimumAmount.Value > keep) keep = floor.MinimumAmount.Value;
            return Math.Min(keep, netBeforeRecovery);
        }

        // ===================================================================== end of service

        private const string ExitTag = "Solde de tout compte";

        public ExitLoanSettlement SettleForExit(long employeeId, DateTime exitDate, decimal available)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLoans);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                var result = new ExitLoanSettlement();
                List<Loan> loans = OldestFirst(uow.Loans.GetByEmployee(employeeId)).ToList();

                // A reprint: the settlement is already in the ledger - return it, write nothing.
                var recorded = new List<LoanMovement>();
                foreach (Loan loan in loans)
                    recorded.AddRange(uow.Loans.GetMovements(loan.Id).Where(m => m.Note != null && m.Note.StartsWith(ExitTag, StringComparison.Ordinal)));
                if (recorded.Count > 0)
                {
                    result.AlreadyRecorded = true;
                    foreach (IGrouping<long, LoanMovement> g in recorded.GroupBy(m => m.LoanId))
                    {
                        Loan loan = loans.First(l => l.Id == g.Key);
                        decimal w = g.Where(m => m.Kind == LoanMovementKind.ExitSettlement).Sum(m => m.Amount);
                        decimal n = g.Where(m => m.Kind == LoanMovementKind.Cancelled).Sum(m => m.Amount);
                        result.Lines.Add(new ExitLoanLine { LoanId = g.Key, Type = loan.Type, Outstanding = w + n, Withheld = w, NotCovered = n });
                    }

                    Totalise(result);
                    return result;
                }

                decimal pot = Math.Max(0m, available);
                uow.BeginTransaction();
                try
                {
                    foreach (Loan loan in loans)
                    {
                        if (loan.Status == LoanStatus.Cancelled) continue;
                        decimal remaining = Remaining(uow, loan.Id);
                        if (remaining <= 0m) continue;

                        decimal take = Math.Min(pot, remaining);
                        decimal rest = remaining - take;
                        pot -= take;
                        if (take > 0m)
                        {
                            uow.Loans.InsertMovement(new LoanMovement
                            {
                                LoanId = loan.Id, EmployeeId = employeeId, Kind = LoanMovementKind.ExitSettlement,
                                Year = exitDate.Year, Month = exitDate.Month, Amount = take, BalanceAfter = rest,
                                Note = ExitTag + " du " + exitDate.ToString("dd/MM/yyyy", Inv) + " : retenu sur le solde"
                            });
                        }

                        if (rest > 0m)
                        {
                            uow.Loans.InsertMovement(new LoanMovement
                            {
                                LoanId = loan.Id, EmployeeId = employeeId, Kind = LoanMovementKind.Cancelled,
                                Year = exitDate.Year, Month = exitDate.Month, Amount = rest, BalanceAfter = 0m,
                                Note = ExitTag + " du " + exitDate.ToString("dd/MM/yyyy", Inv) + " : reste non couvert, du par l'employe hors paie"
                            });
                        }

                        loan.Status = rest > 0m ? LoanStatus.Cancelled : LoanStatus.Settled;
                        uow.Loans.Update(loan);
                        result.Lines.Add(new ExitLoanLine { LoanId = loan.Id, Type = loan.Type, Outstanding = remaining, Withheld = take, NotCovered = rest });
                    }

                    uow.Commit();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }

                Totalise(result);
                if (result.Lines.Count > 0)
                    Audit.Record("Loan", employeeId, AuditAction.Updated, "Prets clotures au solde de tout compte", null, result.Withheld.ToString(Inv));
                return result;
            }
        }

        private static void Totalise(ExitLoanSettlement r)
        {
            r.OutstandingBefore = r.Lines.Sum(l => l.Outstanding);
            r.Withheld = r.Lines.Sum(l => l.Withheld);
            r.NotCovered = r.Lines.Sum(l => l.NotCovered);
        }

        // ===================================================================== the proof

        public LoanLedgerCheck CheckCompany(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                var check = new LoanLedgerCheck();
                var byPayslipLedger = new Dictionary<long, decimal>();

                foreach (Loan loan in uow.Loans.GetByCompany(companyId))
                {
                    List<LoanMovement> movements = uow.Loans.GetMovements(loan.Id).ToList();
                    LoanLedgerTotals t = LoanLedgerMath.Totals(movements);
                    check.TotalGranted += t.Granted;
                    check.TotalDeductedOnPayslips += t.DeductedOnPayslips;
                    check.TotalRepaidByHand += t.RepaidByHand;
                    check.TotalTakenAtExit += t.TakenAtExit;
                    check.TotalWrittenOff += t.WrittenOff;
                    check.TotalRemaining += t.Remaining;

                    if (t.Granted != loan.Principal)
                        check.Problems.Add("Prêt #" + loan.Id + " : montant accordé " + Money(loan.Principal) + " ≠ historique " + Money(t.Granted));

                    // 1.51.0: what an older program withheld on a payslip without recording it is credited
                    // from the payslip itself (no repayment row - the month's row is the anti-double lock).
                    decimal fromSlips = movements.Where(LoanLedgerMath.IsUnrecordedPayslipDeduction).Sum(m => m.Amount)
                                      - movements.Where(IsUnrecordedReversal).Sum(m => m.Amount);
                    decimal live = uow.Loans.GetRepayments(loan.Id).Sum(r => r.Amount) + fromSlips;
                    foreach (IGrouping<long, LoanMovement> g in movements.Where(m => m.PayslipId.HasValue && (LoanLedgerMath.IsUnrecordedPayslipDeduction(m) || IsUnrecordedReversal(m))).GroupBy(m => m.PayslipId.Value))
                    {
                        decimal net = g.Where(LoanLedgerMath.IsUnrecordedPayslipDeduction).Sum(m => m.Amount) - g.Where(IsUnrecordedReversal).Sum(m => m.Amount);
                        if (net == 0m) continue;
                        byPayslipLedger.TryGetValue(g.Key, out decimal acc0);
                        byPayslipLedger[g.Key] = acc0 + net;
                    }

                    if (live != t.DeductedOnPayslips + t.RepaidByHand)
                        check.Problems.Add("Prêt #" + loan.Id + " : remboursements enregistrés " + Money(live) + " ≠ historique " + Money(t.Recovered));

                    if (t.Remaining < 0m)
                        check.Problems.Add("Prêt #" + loan.Id + " : solde négatif " + Money(t.Remaining));

                    foreach (LoanRepayment r in uow.Loans.GetRepayments(loan.Id).Where(x => !x.IsManual && x.PayslipId.HasValue))
                    {
                        byPayslipLedger.TryGetValue(r.PayslipId.Value, out decimal acc);
                        byPayslipLedger[r.PayslipId.Value] = acc + r.Amount;
                    }
                }

                // Every live payslip's recovery lines against what the ledger says that payslip withheld.
                foreach (PayrollRun run in uow.PayrollRuns.Search(companyId, null, null))
                {
                    IReadOnlyDictionary<long, List<PayrollDetail>> runLines = uow.PayrollDetails.GetByRun(run.Id); // 1.64.0: one read per run
                    foreach (Payslip p in uow.Payslips.GetByRun(run.Id))
                    {
                        decimal onSlip = (runLines.TryGetValue(p.Id, out List<PayrollDetail> own) ? own : new List<PayrollDetail>())
                            .Where(d => d.ElementType == ElementType.Deduction && LoanLines.IsRecovery(d.LabelFr))
                            .Sum(d => d.Amount);
                        check.TotalOnLivePayslips += onSlip;
                        byPayslipLedger.TryGetValue(p.Id, out decimal inLedger);
                        if (onSlip != inLedger && (onSlip > 0m || inLedger > 0m))
                        {
                            check.Problems.Add("Bulletin #" + p.Id + " (" + run.PeriodMonth.ToString("00") + "/" + run.PeriodYear + ") : retenu sur le bulletin "
                                + Money(onSlip) + " DA ≠ enregistré sur les prêts " + Money(inLedger) + " DA");
                        }

                        byPayslipLedger.Remove(p.Id);
                    }
                }

                foreach (KeyValuePair<long, decimal> orphan in byPayslipLedger)
                {
                    check.Problems.Add("Retenue de " + Money(orphan.Value) + " DA enregistrée sur un bulletin #" + orphan.Key + " qui n'est plus actif");
                }

                if (check.TotalGranted != check.TotalDeductedOnPayslips + check.TotalRepaidByHand + check.TotalTakenAtExit + check.TotalWrittenOff + check.TotalRemaining)
                {
                    check.Problems.Add("Les totaux ne ferment pas : accordé " + Money(check.TotalGranted) + " ≠ retenu + remboursé + abandonné + restant");
                }

                return check;
            }
        }

        // ===================================================================== internals

        private static LoanSummary Summarise(IUnitOfWork uow, Loan loan, IReadOnlyCollection<int> issuedPeriods)
        {
            return Summarise(loan, uow.Loans.GetMovements(loan.Id).ToList(), uow.Loans.GetRepayments(loan.Id).ToList(), issuedPeriods);
        }

        /// <summary>The loan's position from its ledger and repayments (no read).</summary>
        private static LoanSummary Summarise(Loan loan, List<LoanMovement> movements, List<LoanRepayment> repayments, IReadOnlyCollection<int> issuedPeriods)
        {
            LoanLedgerTotals totals = LoanLedgerMath.Totals(movements);
            decimal outstanding = Math.Max(0m, totals.Remaining);

            var summary = new LoanSummary
            {
                LoanId = loan.Id,
                EmployeeId = loan.EmployeeId,
                Status = loan.Status,
                Type = loan.Type,
                Principal = totals.Granted,
                MonthlyInstallment = loan.MonthlyInstallment,
                Repaid = totals.Recovered,
                Outstanding = outstanding,
                RemainingInstallments = LoanLedgerMath.InstallmentsLeft(outstanding, loan.MonthlyInstallment),
                Carry = Math.Max(0m, totals.Postponed),
                WrittenOff = totals.WrittenOff
            };

            // 1.50.0: months the employer postponed are neither « next » nor « late ».
            var deferred = new HashSet<int>(movements.Where(m => LoanLedgerMath.IsDeferral(m) && m.Year.HasValue && m.Month.HasValue
                    && LoanLedgerMath.IsDeferred(movements, m.Year.Value, m.Month.Value))
                .Select(m => Period(m.Year.Value, m.Month.Value)));

            if (loan.Status == LoanStatus.Active && outstanding > 0m)
            {
                int next = Period(loan.StartYear, loan.StartMonth);
                foreach (LoanRepayment r in repayments) next = Math.Max(next, Period(r.Year, r.Month) + 1);
                foreach (int p in deferred) next = Math.Max(next, p + 1);
                if (issuedPeriods != null) while (issuedPeriods.Contains(next) || deferred.Contains(next)) next++;
                summary.NextYear = next / 12;
                summary.NextMonth = next % 12 + 1;
            }

            ApplyLate(summary, loan, repayments, outstanding, issuedPeriods, deferred);
            return summary;
        }

        /// <summary>
        /// Flags the loan as late when an instalment was due in a month whose payroll was already
        /// ISSUED and nothing was deducted. A month counts as missed when a live payslip exists for
        /// the employee in that month (<paramref name="issuedPeriods"/>), the month is on or after the
        /// loan's start, and the loan has no repayment recorded for it. Only an Active loan with a
        /// positive balance can be late — a suspended, cancelled or settled loan owes nothing now.
        /// </summary>
        private static void ApplyLate(
            LoanSummary summary, Loan loan, List<LoanRepayment> repayments, decimal outstanding,
            IReadOnlyCollection<int> issuedPeriods, ISet<int> deferred = null)
        {
            int missed = MissedInstallments(loan, repayments, outstanding, issuedPeriods, deferred);
            if (missed <= 0) return;

            summary.MissedInstallments = missed;
            summary.MissedAmount = Math.Min(outstanding, missed * loan.MonthlyInstallment);
            summary.IsLate = true;
        }

        private static int MissedInstallments(
            Loan loan, List<LoanRepayment> repayments, decimal outstanding, IReadOnlyCollection<int> issuedPeriods, ISet<int> deferred = null)
        {
            if (loan.Status != LoanStatus.Active || outstanding <= 0m || loan.MonthlyInstallment <= 0m) return 0;
            if (issuedPeriods == null || issuedPeriods.Count == 0) return 0;

            int start = Period(loan.StartYear, loan.StartMonth);
            var paid = new HashSet<int>();
            foreach (LoanRepayment r in repayments) paid.Add(Period(r.Year, r.Month));
            if (deferred != null) foreach (int p in deferred) paid.Add(p); // postponed on purpose: not late

            int missed = 0;
            foreach (int p in issuedPeriods)
            {
                if (p < start) continue;
                if (paid.Contains(p)) continue;
                missed++;
            }

            return missed;
        }

        /// <summary>What is still owed — computed from the ledger, never stored.</summary>
        private static decimal Remaining(IUnitOfWork uow, long loanId)
        {
            return LoanLedgerMath.Totals(uow.Loans.GetMovements(loanId)).Remaining;
        }

        /// <summary>Number of periods up to <paramref name="upToPeriod"/> (included) with a live recovery.</summary>
        private static int CountDeductionPeriods(IUnitOfWork uow, long loanId, int upToPeriod)
        {
            return uow.Loans.GetRepayments(loanId).Count(r => Period(r.Year, r.Month) <= upToPeriod);
        }

        /// <summary>Recomputes the status from the ledger balance after a movement.</summary>
        private static void ReconcileStatus(IUnitOfWork uow, long loanId)
        {
            Loan loan = uow.Loans.GetById(loanId);
            if (loan == null || loan.Status == LoanStatus.Cancelled) return;

            decimal outstanding = Remaining(uow, loanId);

            LoanStatus target = outstanding <= 0m ? LoanStatus.Settled : LoanStatus.Active;

            // Never resurrect a suspended loan here — only toggle between Active/Settled.
            if (loan.Status == LoanStatus.Suspended && target == LoanStatus.Active) return;

            if (loan.Status != target)
            {
                loan.Status = target;
                uow.Loans.Update(loan);
            }
        }

        private static IEnumerable<Loan> OldestFirst(IEnumerable<Loan> loans)
        {
            return loans.OrderBy(l => Period(l.StartYear, l.StartMonth)).ThenBy(l => l.Id);
        }

        private static string Money(decimal value) => value.ToString("N2", CultureInfo.GetCultureInfo("fr-FR"));

        private static int Period(int year, int month) => (year * 12) + (month - 1);
    }
}
