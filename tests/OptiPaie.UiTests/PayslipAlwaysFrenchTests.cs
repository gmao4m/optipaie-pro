using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Payroll;
using OptiPaie.Desktop.Documents;
using QuestPDF.Drawing;
using QuestPDF.Fluent;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// The owner's rule (guide-book batch): the bulletin de paie LEAVES the company, so it is always
    /// French. Printed from the program in French and from the program in Arabic, it is the same PDF,
    /// byte for byte, and it carries no Arabic word. The absence days print as a French word, never as
    /// empty boxes. The simple pay sheet « sans contrat » stays in the office and follows the language.
    /// Built in memory: no database, no live file.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class PayslipAlwaysFrenchTests
    {
        private static readonly DateTime Pinned = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        [OneTimeSetUp]
        public void Fonts()
        {
            if (Application.Current == null)
            {
                var app = new OptiPaie.Desktop.App();
                typeof(OptiPaie.Desktop.App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            typeof(OptiPaie.Desktop.App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts")
                .GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        }

        private static Company Company() => new Company
        {
            Id = 1, NameFr = "SARL Atlas Industrie", NameAr = "شركة أطلس للصناعة",
            AddressFr = "12 rue des Oliviers, Blida", AddressAr = "12 شارع الزيتون، البليدة", CnasEmployerNumber = "16 000000 00"
        };

        private static Employee Employee() => new Employee
        {
            Id = 7, LastNameFr = "HADDAD", FirstNameFr = "Bilal", LastNameAr = "حداد", FirstNameAr = "بلال",
            Poste = "Magasinier", MaritalStatus = MaritalStatus.Married, HireDate = new DateTime(2022, 3, 1), Nss = "000000000000"
        };

        /// <summary>A payslip with everything the program writes itself: base, an unpaid absence, a system
        /// loan line, a leave box, a loan box and the « rectificatif » badge.</summary>
        private static Payslip Slip(bool withoutContract = false)
        {
            var p = new Payslip
            {
                SalaireBrut = 58000m, BaseCotisable = 58000m, CnasEmployee = 5220m, CnasEmployeeRateUsed = 0.09m,
                BaseImposable = 52780m, IrgBrut = 7000m, Irg = 6000m, NetSalaire = 36780m,
                WorkedDays = 29m, WorkableDays = 30m, LegalDeductionsApplied = true,
                WithoutContract = withoutContract, SupersedesPayslipId = 3
            };
            p.Details.Add(new PayrollDetail { LabelFr = "Salaire de base", LabelAr = "الأجر القاعدي", ElementType = ElementType.Gain, Amount = 60000m, IsCnasApplicable = true, DisplayOrder = 0 });
            p.Details.Add(new PayrollDetail { LabelFr = AbsenceLine.LabelFr, LabelAr = AbsenceLine.LabelAr, ElementType = ElementType.Deduction, Quantity = 1m, Amount = 2000m, DisplayOrder = 1 });
            p.Details.Add(new PayrollDetail { LabelFr = "Retenue sur avance", LabelAr = "استرجاع تسبيق على الأجر", ElementType = ElementType.Deduction, Amount = 10000m, DisplayOrder = 2 });
            p.LeaveDays.Add(new PayslipLeaveDay { LabelFr = "Congé annuel", LabelAr = "عطلة سنوية", Category = (int)PaymentCategory.EmployerPaid, Days = 2m });
            p.LeaveDays.Add(new PayslipLeaveDay { LabelFr = "Absence non justifiée", LabelAr = "غياب غير مبرر", Category = (int)PaymentCategory.Unpaid, Days = 1m, WithheldAmount = 2000m });
            p.LoanLines.Add(new PayslipLoanLine { Type = LoanType.Advance, InstallmentNo = 1, InstallmentCount = 2, Withheld = 10000m, BalanceAfter = 10000m });
            return p;
        }

        private static FichePaieModel Model(bool arabicProgram, bool withoutContract = false) =>
            new FicheService().FromPayslip(Company(), Employee(), Slip(withoutContract), arabicProgram, 2026, 12,
                arabicProgram ? "كشف راتب مُصحَّح / BULLETIN DE PAIE RECTIFICATIF" : "BULLETIN DE PAIE RECTIFICATIF / كشف راتب مُصحَّح");

        private static byte[] Pdf(FichePaieModel m) =>
            Document.Create(c => PayslipRender.ComposeOne(m, c))
                .WithMetadata(new DocumentMetadata { CreationDate = Pinned, ModifiedDate = Pinned })
                .GeneratePdf();

        private static IEnumerable<string> Texts(FichePaieModel m)
        {
            yield return m.RevisionMark;
            foreach (FicheLineModel l in m.Lines) { yield return l.Label; yield return l.BaseText; yield return l.TauxText; }
            foreach (FicheLeaveLine l in m.LeaveLines) { yield return l.Label; yield return l.DaysText; yield return l.PayerText; }
            foreach (FicheLoanLine l in m.LoanLines) { yield return l.Label; yield return l.InstallmentText; }
        }

        private static bool HasArabic(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char ch in s) if (ch >= '؀' && ch <= 'ۿ') return true;
            return false;
        }

        [Test]
        public void The_payslip_is_the_same_PDF_in_French_and_Arabic_mode()
        {
            byte[] fr = Pdf(Model(false));
            byte[] ar = Pdf(Model(true));
            Assert.That(ar, Is.EqualTo(fr), "printed from the Arabic program, the bulletin must be the same file as from the French one");
        }

        [Test]
        public void The_program_writes_no_Arabic_word_on_the_payslip()
        {
            FichePaieModel m = Model(true);
            Assert.That(m.IsArabic, Is.False);
            foreach (string t in Texts(m))
                Assert.That(HasArabic(t), Is.False, "Arabic text on the French payslip: « " + t + " »");

            // The Arabic font is never even embedded: the company and the employee have French names.
            string pdf = Encoding.ASCII.GetString(Pdf(m));
            Assert.That(pdf.Contains("Arabic"), Is.False, "an Arabic font was used on the payslip");
        }

        [Test]
        public void The_absence_days_print_as_a_French_word_never_as_boxes()
        {
            FicheLineModel absence = Model(true).Lines.Find(l => l.IsAbsence);
            Assert.That(absence.BaseText, Is.EqualTo("1 jour"));
            Assert.That(FicheService.AbsenceDaysText(0.5m, false), Is.EqualTo("0,5 jour"));
            Assert.That(FicheService.AbsenceDaysText(2m, false), Is.EqualTo("2 jours"));
            Assert.That(FicheService.AbsenceDaysText(2.5m, true), Is.EqualTo("2,5 يوم"), "the pay sheet only (Arabic font)");
        }

        [Test]
        public void The_rectificatif_badge_is_French_only()
        {
            Assert.That(Model(true).RevisionMark, Is.EqualTo(FicheService.RectificatifFr));
            Assert.That(Model(false).RevisionMark, Is.EqualTo(FicheService.RectificatifFr));
        }

        [Test]
        public void The_pay_sheet_without_contract_follows_the_language()
        {
            FichePaieModel ar = Model(true, withoutContract: true);
            Assert.That(ar.IsArabic, Is.True);
            Assert.That(ar.RevisionMark, Is.EqualTo(FicheService.RectificatifAr));
            Assert.That(ar.Lines.Find(l => l.IsAbsence).Label, Is.EqualTo(AbsenceLine.LabelAr));

            FichePaieModel fr = Model(false, withoutContract: true);
            Assert.That(fr.IsArabic, Is.False);
            Assert.That(fr.RevisionMark, Is.EqualTo(FicheService.RectificatifFr));
            Assert.That(Pdf(ar), Is.Not.EqualTo(Pdf(fr)));
        }

        [Test]
        public void A_name_typed_only_in_Arabic_is_still_printed()
        {
            Employee e = Employee();
            e.LastNameFr = string.Empty; e.FirstNameFr = string.Empty;
            FichePaieModel m = new FicheService().FromPayslip(Company(), e, Slip(), false, 2026, 12);
            byte[] pdf = Pdf(m);
            Assert.That(pdf.Length, Is.GreaterThan(1000));
            Assert.That(Encoding.ASCII.GetString(pdf).Contains("Arabic"), Is.True, "his Arabic name needs a font that has the letters");
        }
    }
}
