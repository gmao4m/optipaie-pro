using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.72.0 house style — every paper keeps to its page with very long company and employee names, and carries the
    /// one house footer. Layout only: these documents compute nothing. PAPERS_OUT (optional) keeps a PNG of each page.
    /// </summary>
    [TestFixture]
    public sealed class HouseStyleDocumentTests
    {
        private const string LongCompany = "SOCIÉTÉ À RESPONSABILITÉ LIMITÉE DES GRANDS TRAVAUX ET DE L'INDUSTRIE AGROALIMENTAIRE DU HODNA ET DES HAUTS PLATEAUX";
        private const string LongCompanyAr = "الشركة ذات المسؤولية المحدودة للأشغال الكبرى والصناعات الغذائية للحضنة والهضاب العليا";
        private const string LongEmployee = "ABDERRAHMANE-BOUMEDIENE BENABDELKADER Mohammed El Amine Seif-Eddine";
        private const string LongEmployeeAr = "عبد الرحمن بومدين بن عبد القادر محمد الأمين سيف الدين";

        private Func<DateTime> _savedToday;

        [SetUp] public void SetUp() { _savedToday = HouseFooter.Today; HouseFooter.Today = () => new DateTime(2026, 12, 30); }
        [TearDown] public void TearDown() { HouseFooter.Today = _savedToday; }

        private static int Render(string name, Action<IDocumentContainer> compose)
        {
            byte[] pdf = null;
            Assert.DoesNotThrow(() => pdf = Document.Create(compose).GeneratePdf(), name + " must lay out with very long names");
            Assert.That(pdf.Length, Is.GreaterThan(1000), name);
            string keep = Environment.GetEnvironmentVariable("PAPERS_OUT");
            if (!string.IsNullOrEmpty(keep))
            {
                Directory.CreateDirectory(keep);
                File.WriteAllBytes(Path.Combine(keep, name + ".pdf"), pdf);
                int i = 0;
                foreach (byte[] png in Document.Create(compose).GenerateImages())
                    File.WriteAllBytes(Path.Combine(keep, name + "-p" + (++i) + ".png"), png);
            }
            string ascii = System.Text.Encoding.ASCII.GetString(pdf);
            return Regex.Matches(ascii, @"/Type\s*/Page(?![s\w])").Count;
        }

        [Test]
        public void LeavePapers_StayOnOnePage_WithLongNames()
        {
            var fr = new LeaveDecisionModel
            {
                CompanyName = LongCompany, EmployeeName = LongEmployee, TypeLabel = "Congé annuel",
                PaymentLabel = "Payé (employeur)", StartDate = new DateTime(2026, 7, 1), EndDate = new DateTime(2026, 7, 30),
                Days = 30m, DecisionDate = new DateTime(2026, 6, 20)
            };
            Assert.That(Render("leave-decision-fr", new LeaveDecisionDocument(fr).Compose), Is.EqualTo(1), "decision: one page");

            var ar = new LeaveDecisionModel
            {
                CompanyName = LongCompany, CompanyNameAr = LongCompanyAr, EmployeeName = LongEmployee, EmployeeNameAr = LongEmployeeAr,
                TypeLabel = "عطلة سنوية", PaymentLabel = "مدفوعة (المستخدِم)", StartDate = new DateTime(2026, 7, 1), EndDate = new DateTime(2026, 7, 30),
                Days = 30m, DecisionDate = new DateTime(2026, 6, 20)
            };
            Assert.That(Render("leave-decision-ar", new LeaveDecisionDocument(ar, true).Compose), Is.EqualTo(1), "Arabic decision: one page");

            Assert.That(Render("leave-balance", new LeaveBalanceCertificateDocument(new LeaveBalanceCertificateModel
            {
                CompanyName = LongCompany, EmployeeName = LongEmployee, Year = 2026,
                Entitlement = 30m, Taken = 12m, Pending = 3m, Available = 15m
            }).Compose), Is.EqualTo(1), "balance certificate: one page");

            Assert.That(Render("leave-settlement", new LeaveSettlementDocument(new FinalSettlement
            {
                EmployeeName = LongEmployee, ExitDate = new DateTime(2026, 6, 30), Acquired = 15m, Taken = 0m,
                RemainingDays = 15m, MonthlySalary = 40000m, DailyRate = 40000m / 30m, Amount = 20000m
            }, LongCompany).Compose), Is.EqualTo(1), "settlement: one page");
        }

        [Test]
        public void WorkCertificates_StayOnOnePage_WithLongNames()
        {
            foreach (CertificateType type in Enum.GetValues(typeof(CertificateType)).Cast<CertificateType>())
            {
                var model = new CertificateRenderModel
                {
                    Company = new Company
                    {
                        NameFr = LongCompany, NameAr = LongCompanyAr,
                        AddressFr = "Zone Industrielle, Lot 24, Route Nationale n° 5, Bordj Bou Arreridj, 34000",
                        AddressAr = "المنطقة الصناعية، القطعة 24، الطريق الوطني رقم 5، برج بوعريريج",
                        Rc = "34/00-1234567 B 09", Nif = "099834010001234", City = "Bordj Bou Arreridj"
                    },
                    Employee = new Employee
                    {
                        LastNameFr = "ABDERRAHMANE-BOUMEDIENE BENABDELKADER", FirstNameFr = "Mohammed El Amine Seif-Eddine",
                        LastNameAr = "عبد الرحمن بومدين بن عبد القادر", FirstNameAr = "محمد الأمين سيف الدين",
                        Nss = "88 0412 1234 56", Poste = "Responsable administratif, financier et des ressources humaines",
                        HireDate = new DateTime(2012, 3, 15), ExitDate = new DateTime(2026, 8, 31)
                    },
                    Certificate = new WorkCertificate { Type = type, Reference = "ATT-2026-0042", IssueDate = new DateTime(2026, 9, 8), Purpose = "Pour servir et valoir ce que de droit auprès de la banque" },
                    MonthlySalary = 185000m, SeniorityYears = 14, SeniorityMonths = 5
                };
                Assert.That(Render("certificate-" + type, new WorkCertificateDocument(model).Compose), Is.EqualTo(1), type + ": the signature stays on page 1");
            }
        }
    }
}
