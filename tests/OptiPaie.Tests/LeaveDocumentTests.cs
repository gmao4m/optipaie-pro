using System;
using System.IO;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;

namespace OptiPaie.Tests
{
    /// <summary>The three leave printouts (décision, attestation de solde, reliquat) generate a non-empty PDF without error.</summary>
    [TestFixture]
    public sealed class LeaveDocumentTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-leavedoc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, true); } catch { /* ignore */ }
        }

        [Test]
        public void Decision_GeneratesPdf()
        {
            var doc = new LeaveDecisionDocument(new LeaveDecisionModel
            {
                CompanyName = "SARL Test", EmployeeName = "BENALI Karim", TypeLabel = "Congé annuel",
                PaymentLabel = "Payé (employeur)", StartDate = new DateTime(2025, 6, 1), EndDate = new DateTime(2025, 6, 5),
                Days = 5m, DecisionDate = new DateTime(2025, 6, 1)
            });

            string path = Path.Combine(_dir, "decision.pdf");
            Assert.DoesNotThrow(() => Document.Create(doc.Compose).GeneratePdf(path));
            Assert.That(new FileInfo(path).Length, Is.GreaterThan(500));

            var arabic = new LeaveDecisionDocument(new LeaveDecisionModel
            {
                CompanyName = "SARL Test", CompanyNameAr = "ش.ذ.م.م أطلس 2", EmployeeName = "BENALI Karim", EmployeeNameAr = "بن علي كريم",
                TypeLabel = "عطلة سنوية", PaymentLabel = "مدفوعة (المستخدِم)", StartDate = new DateTime(2025, 6, 1), EndDate = new DateTime(2025, 6, 5),
                Days = 5m, DecisionDate = new DateTime(2025, 6, 1)
            }, true);
            string pathAr = Path.Combine(_dir, "decision-ar.pdf");
            Assert.DoesNotThrow(() => Document.Create(arabic.Compose).GeneratePdf(pathAr));
            string keep = Environment.GetEnvironmentVariable("PAPERS_OUT");
            if (!string.IsNullOrEmpty(keep)) { File.Copy(path, Path.Combine(keep, "decision-fr.pdf"), true); File.Copy(pathAr, Path.Combine(keep, "decision-ar.pdf"), true); }
        }

        [Test]
        public void BalanceCertificate_GeneratesPdf()
        {
            var doc = new LeaveBalanceCertificateDocument(new LeaveBalanceCertificateModel
            {
                CompanyName = "SARL Test", EmployeeName = "BENALI Karim", Year = 2025,
                Entitlement = 30m, Taken = 12m, Pending = 3m, Available = 15m
            });

            string path = Path.Combine(_dir, "cert.pdf");
            Assert.DoesNotThrow(() => Document.Create(doc.Compose).GeneratePdf(path));
            Assert.That(new FileInfo(path).Length, Is.GreaterThan(500));
        }

        [Test]
        public void Settlement_GeneratesPdf()
        {
            var doc = new LeaveSettlementDocument(new FinalSettlement
            {
                EmployeeName = "BENALI Karim", ExitDate = new DateTime(2025, 6, 30), Acquired = 15m, Taken = 0m,
                RemainingDays = 15m, MonthlySalary = 40000m, DailyRate = 40000m / 30m, Amount = 20000m
            }, "SARL Test");

            string path = Path.Combine(_dir, "settlement.pdf");
            Assert.DoesNotThrow(() => Document.Create(doc.Compose).GeneratePdf(path));
            Assert.That(new FileInfo(path).Length, Is.GreaterThan(500));
        }

        [Test]
        public void Settlement_FrenchAndArabicVersions_WithLoans_GeneratePdf()
        {
            var s = new FinalSettlement
            {
                EmployeeName = "SLIMANI Ryad", ExitDate = new DateTime(2026, 10, 31), Acquired = 25m, Taken = 0m,
                RemainingDays = 25m, MonthlySalary = 68000m, DailyRate = 68000m / 30m, Amount = 56666.67m
            };
            var loans = new OptiPaie.Core.Dtos.ExitLoanSettlement { Withheld = 30000m, OutstandingBefore = 30000m };
            loans.Lines.Add(new OptiPaie.Core.Dtos.ExitLoanLine { LoanId = 1, Type = OptiPaie.Core.Enums.LoanType.Loan, Outstanding = 30000m, Withheld = 30000m });
            foreach (bool arabic in new[] { false, true })
            {
                var doc = new LeaveSettlementDocument(s, arabic ? "ش.ذ.م.م أطلس للصناعة" : "SARL Atlas Industrie", loans, arabic);
                string path = Path.Combine(_dir, arabic ? "settlement-ar.pdf" : "settlement-fr.pdf");
                Assert.DoesNotThrow(() => Document.Create(doc.Compose).GeneratePdf(path));
                Assert.That(new FileInfo(path).Length, Is.GreaterThan(500));
            }
        }
    }
}
