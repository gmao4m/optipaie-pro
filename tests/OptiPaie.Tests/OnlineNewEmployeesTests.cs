using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Online;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Services;
using OptiPaie.Services.ImportExport;
using OptiPaie.Services.Online;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.66.2: an online user creates employees (the form and the Excel import) while the administrator's program is
    /// closed. They wait on his PC, he works with them at once, and the office enters them once when it opens, with a
    /// final number and everything he attached to them.
    /// </summary>
    public sealed partial class OnlineLinkTests
    {
        private const string LeadingZeros = "000123456789"; // 12 digits beginning with three zeros

        /// <summary>The 11 employees of the HR manager's file (made-up people, the shape of a real file).</summary>
        private static ImportTable ElevenFromExcel()
        {
            string[] headers = { "Nom", "Prénom", "Sexe", "Date de naissance", "N° sécurité sociale", "Date de recrutement",
                "Type de contrat", "Salaire de base", "Mode de paiement", "Indemnité panier (DA)" };
            var rows = new List<IReadOnlyList<string>>();
            for (int i = 1; i <= 11; i++)
                rows.Add(new[]
                {
                    "EMPLOYE" + i, "Prenom" + i,
                    i == 4 ? string.Empty : i % 2 == 0 ? "Féminin" : "Masculin", // row 4: the sex is not in the file
                    "1990-01-" + i.ToString("00"),
                    i == 1 ? LeadingZeros : "1990" + i.ToString("00000000"),
                    "2025-03-01", "CDI", (40000 + i).ToString(), "Espèces", i == 2 ? "4 400,00" : string.Empty
                });
            return new ImportTable(headers, rows);
        }

        private static IReadOnlyDictionary<string, string> ElevenMapping() => new Dictionary<string, string>
        {
            [EmployeeImportColumns.LastNameFr] = "Nom", [EmployeeImportColumns.FirstNameFr] = "Prénom", [EmployeeImportColumns.Gender] = "Sexe",
            [EmployeeImportColumns.BirthDate] = "Date de naissance", [EmployeeImportColumns.Nss] = "N° sécurité sociale",
            [EmployeeImportColumns.HireDate] = "Date de recrutement", [EmployeeImportColumns.Contract] = "Type de contrat",
            [EmployeeImportColumns.BaseSalary] = "Salaire de base", [EmployeeImportColumns.Payment] = "Mode de paiement",
            [EmployeeImportColumns.Panier] = "Indemnité panier (DA)",
        };

        private static string Text(SqliteConnectionFactory f, string sql)
        {
            using (System.Data.SQLite.SQLiteConnection c = f.CreateOpenConnection())
            using (System.Data.SQLite.SQLiteCommand q = c.CreateCommand()) { q.CommandText = sql; return Convert.ToString(q.ExecuteScalar()); }
        }

        [Test]
        public async Task The_HR_manager_imports_11_employees_with_the_office_closed_and_they_arrive_once()
        {
            OnlineUser u = await _host.TurnOn(User("Amel", UserRole.Hr));
            Pc p = await Join(u, "PC-RH");
            try
            {
                await Until(() => p.Link.Connected, "connected");
                int officeBefore = Count(_admin, "SELECT COUNT(*) FROM Employees");
                _host.Dispose(); // the owner's PC is off today
                await Until(() => !p.Link.Connected, "the office is closed");

                // P1 - the import, on her PC, as the screen makes it.
                var io = new EmployeeImportExportService(new UnitOfWorkFactory(p.Db), new EmployeeValidator(), AccessContext.Unrestricted);
                Result<ImportSummary> done = With(p.Link.BeforeWrite, () => io.Commit(_company, ElevenFromExcel(), ElevenMapping(), DuplicateResolution.SkipDuplicates, "employes.xlsx"));
                Assert.That(done.IsSuccess, Is.True, done.Error);
                Assert.That(done.Value.Created, Is.EqualTo(11));
                Assert.That(done.Value.ActiveContracts, Is.EqualTo(11));
                Assert.That(Count(p.Db, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(officeBefore + 11), "she sees them at once");
                // 1.66.2: p.Link.Waiting (its own waiting list). 1.69.0: the same saves wait in her change log.
                Assert.That(p.Link.Status.Waiting, Is.GreaterThan(0));
                Assert.That(p.Link.WaitingEmployees, Is.EqualTo(11), "the count she reads");
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(officeBefore), "nothing at the office yet");

                // P4 - the same file a second time: nobody twice.
                Result<ImportSummary> again = With(p.Link.BeforeWrite, () => io.Commit(_company, ElevenFromExcel(), ElevenMapping(), DuplicateResolution.SkipDuplicates, "employes.xlsx"));
                Assert.That(again.IsSuccess, Is.True, again.Error);
                Assert.That(again.Value.Created, Is.EqualTo(0), "nobody twice");
                Assert.That(again.Value.SkippedDuplicates, Is.EqualTo(11), "each one reported as already present");
                Assert.That(Count(p.Db, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(officeBefore + 11));
                Assert.That(p.Link.WaitingEmployees, Is.EqualTo(11));

                // She works with them at once: a day of attendance for the first one.
                long first = Count(p.Db, "SELECT Id FROM Employees WHERE LastNameFr='EMPLOYE1'");
                var days = new AttendanceService(new UnitOfWorkFactory(p.Db), AccessContext.Unrestricted);
                Assert.That(With(p.Link.BeforeWrite, () => days.SetDayStatus(first, new DateTime(2026, 12, 21), AttendanceStatus.Absent)).IsSuccess);

                // Changing someone who was already at the office still needs the office.
                Employee known = p.Employees.Get(Count(p.Db, "SELECT Id FROM Employees WHERE LastNameFr='BENALI'"));
                known.Poste = "Chef";
                // 1.66.2: refused with AddOnly (changing someone already at the office needed the office).
                // 1.69.0 (brief, Part 1): she changes him too, with the office closed; it waits and arrives.
                Assert.That(With(p.Link.BeforeWrite, () => p.Employees.Update(known)).IsSuccess, "changed with the office closed");

                // P5 - three restarts of her program (and of her PC: everything is in files).
                for (int restart = 1; restart <= 3; restart++)
                {
                    p.Dispose();
                    System.Data.SQLite.SQLiteConnection.ClearAllPools();
                    p = Open("PC-RH");
                    Assert.That(p.Link.Status.Waiting, Is.GreaterThan(0), "still waiting, restart " + restart); // 1.66.2: p.Link.Waiting
                    Assert.That(p.Link.WaitingEmployees, Is.EqualTo(11), "restart " + restart);
                    Assert.That(Count(p.Db, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(officeBefore + 11), "restart " + restart);
                }

                // Meanwhile at the office: someone else is hired (his number is the one her first new employee has on
                // her PC), and employee n° 5 of her file was already typed there (same social security number).
                long officeHire = _employees.Create(Emp("BUREAU")).Value;
                Employee five = Emp("EMPLOYE5-BUREAU");
                five.Nss = "1990" + 5.ToString("00000000");
                long officeFive = _employees.Create(five).Value;
                // 1.66.2: Is.EqualTo(first) — her new employee and the office's hire had the same number, and the renumbering
                // had to keep them apart. 1.69.0: an online PC numbers its new records in its own range, so they never meet;
                // the links (her day on HER employee, nothing on the office's hire) are still checked below.
                Assert.That(officeHire, Is.Not.EqualTo(first), "two different numbers by construction");

                var not = new List<string>();
                p.Link.NotEntered += list => { lock (not) not.AddRange(list); };
                (_host = NewHost()).Start(); // the owner opens his program
                await Until(() => p.Link.Connected && !p.Link.Waiting && p.Link.Status.Waiting == 0 && p.Link.UpToDate, "everything is in", 60);

                // 10 new ones once, n° 5 not twice.
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(officeBefore + 2 + 10));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr LIKE 'EMPLOYE%' AND LastNameFr NOT LIKE '%BUREAU'"), Is.EqualTo(10));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr='EMPLOYE5'"), Is.EqualTo(0), "already there: not created");
                Assert.That(Text(_admin, "SELECT Poste FROM Employees WHERE LastNameFr='BENALI'"), Is.EqualTo("Chef"), "her change of an office employee arrived");
                Assert.That(Count(_admin, "SELECT COUNT(*) - COUNT(DISTINCT Nss) FROM Employees WHERE IFNULL(Nss,'')<>''"), Is.EqualTo(0), "no number twice");
                Assert.That(Text(_admin, "SELECT Nss FROM Employees WHERE LastNameFr='EMPLOYE1'"), Is.EqualTo(LeadingZeros), "byte for byte");
                for (int i = 2; i <= 11; i++)
                    if (i != 5) Assert.That(Text(_admin, "SELECT Nss FROM Employees WHERE LastNameFr='EMPLOYE" + i + "'"), Is.EqualTo("1990" + i.ToString("00000000")));

                // Each one has his own contract, his prime and his note, on his number at the office.
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM EmploymentContracts c JOIN Employees e ON e.Id=c.EmployeeId WHERE e.LastNameFr LIKE 'EMPLOYE%' AND e.LastNameFr NOT LIKE '%BUREAU' AND c.Status=" + (int)ContractStatus.Active), Is.EqualTo(10));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM EmploymentContracts WHERE EmployeeId IN (" + officeHire + "," + officeFive + ")"), Is.EqualTo(0), "the office's own people get nothing of hers");
                Assert.That(Count(_admin, "SELECT CAST(c.BaseSalary AS INTEGER) FROM EmploymentContracts c JOIN Employees e ON e.Id=c.EmployeeId WHERE e.LastNameFr='EMPLOYE7'"), Is.EqualTo(40007));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM EmployeeElements x JOIN Employees e ON e.Id=x.EmployeeId WHERE e.LastNameFr='EMPLOYE2'"), Is.EqualTo(1), "her panier");
                long four = Count(_admin, "SELECT Id FROM Employees WHERE LastNameFr='EMPLOYE4'");
                Assert.That(Text(_admin, "SELECT SettingValue FROM AppSettings WHERE SettingKey='Employee.ToCheck." + four + "'"), Does.Contain("Sexe"), "the note follows him");

                // The day she typed belongs to her employee, not to the office's hire with the same old number.
                long firstAtOffice = Count(_admin, "SELECT Id FROM Employees WHERE LastNameFr='EMPLOYE1'");
                Assert.That(firstAtOffice, Is.Not.EqualTo(first));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + firstAtOffice), Is.EqualTo(1));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + officeHire), Is.EqualTo(0));

                // Both PCs agree, and she was told about n° 5.
                Assert.That(Count(p.Db, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(Count(_admin, "SELECT COUNT(*) FROM Employees")));
                await Until(() => { lock (not) return not.Any(x => x.Contains("EMPLOYE5") && x.Contains("Déjà présent")); }, "she reads that n° 5 was already there", 10);

                // The office restarts twice more: nothing is entered again.
                for (int morning = 2; morning <= 3; morning++)
                {
                    _host.Dispose();
                    await Until(() => !p.Link.Connected, "closed");
                    (_host = NewHost()).Start();
                    await Until(() => p.Link.Connected && p.Link.UpToDate, "open again " + morning, 60);
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(officeBefore + 12), "morning " + morning);
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(1), "morning " + morning);
                }
            }
            finally { p.Dispose(); }
        }

        [Test]
        public async Task An_employee_made_by_hand_with_the_office_closed_arrives_with_his_days_and_his_advance()
        {
            OnlineUser u = await _host.TurnOn(User("Samir", UserRole.Admin));
            using (Pc p = await Join(u, "PC-B"))
            {
                await Until(() => p.Link.Connected, "connected");
                _host.Dispose();
                await Until(() => !p.Link.Connected, "the office is closed");

                // The form: the employee, then his contract (two saves, as the screen makes them).
                var uow = new UnitOfWorkFactory(p.Db);
                Employee nadir = Emp("NADIR");
                nadir.Nss = "000987654321";
                nadir.BirthDate = new DateTime(1995, 5, 5);
                long local = Save(p.Link.BeforeWrite, p.Employees, nadir).Value;
                Result<long> contract = With(p.Link.BeforeWrite, () => new ContractService(uow, AccessContext.Unrestricted).CreateFromEmployee(local, null, false));
                Assert.That(contract.IsSuccess, Is.True, contract.Error);

                // Three days and an advance for him, at once.
                var days = new AttendanceService(uow, AccessContext.Unrestricted);
                for (int d = 15; d <= 17; d++) Assert.That(With(p.Link.BeforeWrite, () => days.SetDayStatus(local, new DateTime(2026, 12, d), AttendanceStatus.Absent)).IsSuccess);
                var advance = new Loan { EmployeeId = local, Type = LoanType.Advance, Principal = 6000m, MonthlyInstallment = 6000m, StartYear = 2026, StartMonth = 12 };
                Assert.That(With(p.Link.BeforeWrite, () => new LoanService(uow, AccessContext.Unrestricted).Save(advance)).IsSuccess);
                Assert.That(p.Link.WaitingEmployees, Is.EqualTo(1));

                // No payslip can be made for him on this PC before the office has him.
                // 1.66.2: p.Link.BeforeWrite("payroll") refused with NoConnection. 1.69.0: the payroll offline follows the month
                // lease, which the office holds by default: this PC is refused for the month, the office named.
                SectionBusyException noPay = p.Link.Leases.Check(_company, 2026, 12);
                Assert.That(noPay?.Reason, Is.EqualTo(SectionBusyReason.MonthLease));
                Assert.That(noPay.UserName, Does.Contain("administrateur"));

                long officeHire = _employees.Create(Emp("BUREAU")).Value; // the office took his number meanwhile
                Assert.That(officeHire, Is.Not.EqualTo(local)); // 1.66.2: Is.EqualTo(local); 1.69.0: his own range (see above)

                (_host = NewHost()).Start();
                await Until(() => p.Link.Connected && !p.Link.Waiting && p.Link.Status.Waiting == 0 && p.Link.UpToDate, "everything is in", 60);

                long his = Count(_admin, "SELECT Id FROM Employees WHERE LastNameFr='NADIR'");
                Assert.That(his, Is.Not.EqualTo(local));
                Assert.That(Text(_admin, "SELECT Nss FROM Employees WHERE Id=" + his), Is.EqualTo("000987654321"));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM EmploymentContracts WHERE EmployeeId=" + his + " AND Status=" + (int)ContractStatus.Active), Is.EqualTo(1));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + his), Is.EqualTo(3));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Loans WHERE EmployeeId=" + his + " AND CAST(Principal AS REAL)=6000"), Is.EqualTo(1));
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + officeHire), Is.EqualTo(0), "nothing on the office's hire");
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Loans WHERE EmployeeId=" + officeHire), Is.EqualTo(0));
                // Money: what was lent equals what the ledger says, to the centime.
                Assert.That(Count(_admin, "SELECT CAST(ROUND((SELECT SUM(CAST(Principal AS REAL)) FROM Loans) - (SELECT SUM(CAST(Amount AS REAL)) FROM LoanMovements), 2) * 100 AS INTEGER)"), Is.EqualTo(0));
                Assert.That(Count(p.Db, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(Count(_admin, "SELECT COUNT(*) FROM Employees")), "both PCs agree");
            }
        }
    }
}
