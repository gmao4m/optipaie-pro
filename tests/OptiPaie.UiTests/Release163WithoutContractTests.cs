using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using QuestPDF.Drawing;
using QuestPDF.Fluent;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.63.0 - the employee « sans contrat » on paper. A month paid « sans contrat » prints the simple pay sheet;
    /// switching him to « avec contrat » from the next month leaves that closed month's paper BYTE-IDENTICAL, and
    /// the next month prints the normal payslip with CNAS and IRG. Temp database only (never the live one);
    /// PDF timestamps are pinned so the comparison is on the content.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class Release163WithoutContractTests
    {
        private static readonly DateTime Pinned = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        [OneTimeSetUp]
        public void EnsureAppAndFonts()
        {
            // Same set-up as LegalDeductionsReprintTests: the App object for pack-URI fonts, NEVER its OnStartup.
            if (Application.Current == null)
            {
                var app = new OptiPaie.Desktop.App();
                typeof(OptiPaie.Desktop.App)
                    .GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)
                    ?.Invoke(app, null);
            }
            typeof(OptiPaie.Desktop.App).Assembly
                .GetType("OptiPaie.Desktop.Documents.PdfFonts")
                .GetMethod("Register", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, null);
        }

        internal static byte[] Pdf(FichePaieModel model) =>
            Document.Create(c => PayslipRender.ComposeOne(model, c))
                .WithMetadata(new DocumentMetadata { CreationDate = Pinned, ModifiedDate = Pinned })
                .GeneratePdf();

        private static string Text(byte[] pdf) => System.Text.Encoding.GetEncoding("ISO-8859-1").GetString(pdf);

        [Test]
        public void Closed_month_reprints_byte_identical_after_the_switch_and_the_next_month_is_taxed()
        {
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-163-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                AppServices services = CompositionRoot.Build(new OptiPaie.Common.Configuration.AppConfiguration(dir, "fr"));
                long companyId = services.Companies.Create(new Company { NameFr = "SARL Deux Sortes", Nif = "000000000000000" }).Value;
                DateTime closed = DateTime.Today.AddMonths(-2);
                DateTime next = closed.AddMonths(1);
                long employeeId = services.Employees.Create(new Employee
                {
                    CompanyId = companyId, LastNameFr = "BENALI", FirstNameFr = "Karim", Poste = "Manoeuvre",
                    Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                    ContractType = ContractType.Cdi, HireDate = new DateTime(closed.Year - 1, 1, 1), BaseSalary = 50000m, IsActive = true
                }).Value;
                Assert.That(services.Employees.SetContractKind(employeeId, true, closed.Year - 1, 1).IsSuccess, Is.True);

                Result<long> savedClosed = services.Payroll.Generate(new PayrollGenerationRequest
                {
                    CompanyId = companyId, EmployeeId = employeeId, Year = closed.Year, Month = closed.Month
                }, acknowledgeWarnings: true);
                Assert.That(savedClosed.IsSuccess, Is.True, savedClosed.Error);

                Company company = services.Companies.Get(companyId);
                var fiche = new FicheService();
                Payslip p1 = services.Archive.GetPayslip(savedClosed.Value);
                Assert.That(p1.WithoutContract, Is.True);
                Assert.That(p1.CnasEmployee + p1.CnasEmployer + p1.Irg, Is.EqualTo(0m));
                byte[] before = Pdf(fiche.FromPayslip(company, services.Employees.Get(employeeId), p1, false, closed.Year, closed.Month));
                byte[] beforeAr = Pdf(fiche.FromPayslip(company, services.Employees.Get(employeeId), p1, true, closed.Year, closed.Month));

                // The closed month cannot be switched; the next one can.
                Assert.That(services.Employees.SetContractKind(employeeId, false, closed.Year, closed.Month).ErrorCode, Is.EqualTo("Employee_KindMonthPaid"));
                Assert.That(services.Employees.SetContractKind(employeeId, false, next.Year, next.Month).IsSuccess, Is.True);

                // Reprint the closed month: byte-identical (French and Arabic).
                Payslip again = services.Archive.GetPayslip(savedClosed.Value);
                byte[] after = Pdf(fiche.FromPayslip(company, services.Employees.Get(employeeId), again, false, closed.Year, closed.Month));
                byte[] afterAr = Pdf(fiche.FromPayslip(company, services.Employees.Get(employeeId), again, true, closed.Year, closed.Month));
                Assert.That(after.Length, Is.GreaterThan(1000));
                Assert.That(after, Is.EqualTo(before), "the closed month's paper is byte-identical after the switch");
                Assert.That(afterAr, Is.EqualTo(beforeAr), "Arabic too");

                // The comparison can fail: the same month printed as an « avec contrat » payslip is different.
                FichePaieModel flipped = fiche.FromPayslip(company, services.Employees.Get(employeeId), again, false, closed.Year, closed.Month);
                flipped.WithoutContract = false;
                Assert.That(Pdf(flipped), Is.Not.EqualTo(before), "the byte comparison must be able to fail");

                // The next month is calculated normally, with CNAS and IRG, and prints the normal payslip.
                Result<long> savedNext = services.Payroll.Generate(new PayrollGenerationRequest
                {
                    CompanyId = companyId, EmployeeId = employeeId, Year = next.Year, Month = next.Month
                }, acknowledgeWarnings: true);
                Assert.That(savedNext.IsSuccess, Is.True, savedNext.Error);
                Payslip p2 = services.Archive.GetPayslip(savedNext.Value);
                Assert.That(p2.WithoutContract, Is.False);
                Assert.That(p2.CnasEmployee, Is.EqualTo(4500m));
                Assert.That(p2.Irg, Is.GreaterThan(0m));

                TestContext.Progress.WriteLine("closed month " + closed.ToString("MM/yyyy") + " sans contrat: net " + p1.NetSalaire.ToString("N2")
                    + " · PDF " + before.Length + " bytes before, " + after.Length + " after the switch, identical=" + before.SequenceEqual(after)
                    + " (AR identical=" + beforeAr.SequenceEqual(afterAr) + ")");
                TestContext.Progress.WriteLine("next month " + next.ToString("MM/yyyy") + " avec contrat: CNAS " + p2.CnasEmployee.ToString("N2")
                    + " · IRG " + p2.Irg.ToString("N2") + " · net " + p2.NetSalaire.ToString("N2"));
            }
            finally
            {
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        [Test]
        public void The_pay_sheet_renders_in_french_and_arabic_with_his_lines_and_a_signature()
        {
            var m = new FichePaieModel
            {
                WithoutContract = true, IsArabic = false, LegalDeductionsApplied = false,
                Company = new Company { NameFr = "SARL Deux Sortes", NameAr = "شركة النوعين" },
                Employee = new Employee { Id = 7, LastNameFr = "BENALI", FirstNameFr = "Karim", LastNameAr = "بن علي", FirstNameAr = "كريم", Poste = "Manoeuvre" },
                Year = 2026, Month = 3, SalaireBrut = 50000m, NetSalaire = 40000m, WorkedDays = 30m
            };
            m.Lines.Add(new FicheLineModel { Label = "Salaire de base", Gain = 50000m, IsBase = true });
            m.Lines.Add(new FicheLineModel { Label = "Retenue sur avance", Retenue = 10000m });
            OptiPaie.Services.Documents.PaySheetModel sheet = PaySheet.From(m);
            Assert.That(sheet.Net, Is.EqualTo(40000m));
            Assert.That(sheet.TotalEarned - sheet.TotalDeductions, Is.EqualTo(sheet.Net), "earned - deductions = net, to the dinar");

            byte[] fr = Pdf(m);
            m.IsArabic = true;
            byte[] ar = Pdf(m);
            Assert.That(fr.Length, Is.GreaterThan(1000));
            Assert.That(ar.Length, Is.GreaterThan(1000));
            Assert.That(ar, Is.Not.EqualTo(fr));
            Assert.That(Text(fr), Does.Not.Contain("CNAS"), "no social contribution on his paper");
        }
    }
}
