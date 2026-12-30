using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels.Performance
{
    /// <summary>
    /// 1.70.0 — « Évaluer »: the evaluation a customer actually uses. One grid of criteria already filled in, the whole
    /// team on one screen, each criterion marked 1 to 5 with a word, one « Enregistrer » button. It ends in an answer
    /// (total, verdict, rank, change since last time), a list the owner wants (best, dropped, promotion candidates),
    /// and a one-page French sheet to sign. Stored in the same tables as the detailed evaluation, so the other tabs
    /// and reports keep working.
    /// </summary>
    public sealed class QuickEvaluationViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private long _companyId;
        private PeriodChoice _period;
        private string _department, _message;
        private bool _editing, _loading;
        private QuickRowViewModel _selected;
        private QuickBoard _board;

        public QuickEvaluationViewModel(AppServices services)
        {
            _services = services;
            SaveCommand = new RelayCommand(Save, () => Rows.Any(r => r.Dirty));
            EditCriteriaCommand = new RelayCommand(StartEdit);
            AddCriterionCommand = new RelayCommand(() => CriteriaEdit.Add(new CriterionEdit(string.Empty, this)));
            RemoveCriterionCommand = new RelayCommand(o => { if (o is CriterionEdit c) CriteriaEdit.Remove(c); });
            SaveCriteriaCommand = new RelayCommand(SaveCriteria);
            CancelCriteriaCommand = new RelayCommand(() => Editing = false);
            SelectCommand = new RelayCommand(o => Selected = o as QuickRowViewModel);
            PrintCommand = new RelayCommand(Print, () => Selected?.Row.Done == true);
        }

        internal static string One(string bilingual) => ServiceText.Show(bilingual);
        /// <summary>The screen's language (short words too: the sentence splitter only cuts whole sentences).</summary>
        internal static string Tr(string fr, string ar) => TranslationSource.Instance.IsRightToLeft ? ar : fr;
        internal static CultureInfo Fr => CultureInfo.GetCultureInfo("fr-FR");

        public ObservableCollection<PeriodChoice> Periods { get; } = new ObservableCollection<PeriodChoice>();
        public ObservableCollection<string> Departments { get; } = new ObservableCollection<string>();
        public ObservableCollection<string> Criteria { get; } = new ObservableCollection<string>();
        public ObservableCollection<QuickRowViewModel> Rows { get; } = new ObservableCollection<QuickRowViewModel>();
        public ObservableCollection<CriterionEdit> CriteriaEdit { get; } = new ObservableCollection<CriterionEdit>();
        public ObservableCollection<string> Best { get; } = new ObservableCollection<string>();
        public ObservableCollection<string> Dropped { get; } = new ObservableCollection<string>();
        public ObservableCollection<QuickRowViewModel> Candidates { get; } = new ObservableCollection<QuickRowViewModel>();

        public ICommand SaveCommand { get; }
        public ICommand EditCriteriaCommand { get; }
        public ICommand AddCriterionCommand { get; }
        public ICommand RemoveCriterionCommand { get; }
        public ICommand SaveCriteriaCommand { get; }
        public ICommand CancelCriteriaCommand { get; }
        public ICommand SelectCommand { get; }
        public ICommand PrintCommand { get; }

        public PeriodChoice SelectedPeriod
        {
            get => _period;
            set { if (Set(ref _period, value) && !_loading) LoadBoard(); }
        }

        public string SelectedDepartment
        {
            get => _department;
            set { if (Set(ref _department, value) && !_loading) Filter(); }
        }

        public bool Editing { get => _editing; private set => Set(ref _editing, value); }
        public string Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
        public bool HasMessage => !string.IsNullOrEmpty(_message);
        public bool HasRows => Rows.Count > 0;
        public bool NoEmployees => !HasRows;
        public string EmptyText => One(Tr("Aucun employé actif. Ajoutez vos employés dans « Employés », puis revenez ici pour les évaluer.", "لا يوجد موظف نشط. أضف موظفيك في « الموظفون »، ثم عد هنا لتقييمهم."));
        public string Intro => One(Tr("Choisissez la période, donnez une note de 1 à 5 à chaque critère, puis « Enregistrer les notes ». Cliquez sur un nom pour voir son résultat et imprimer sa fiche.", "اختر الفترة، أعط علامة من 1 إلى 5 لكل معيار، ثم « حفظ العلامات ». اضغط على اسم لترى نتيجته وتطبع بطاقته."));
        public string PromotionNote => One(Tr("Le mérite vient de l'évaluation (Très bien ou Excellent). Cochez vous-même s'il y a un poste disponible et si l'aptitude est confirmée.", "الجدارة تأتي من التقييم (جيد جدا أو ممتاز). ضع علامة بنفسك إذا كان هناك منصب شاغر وإذا تأكدت الكفاءة."));
        public bool HasBest => Best.Count > 0;
        public bool HasDropped => Dropped.Count > 0;
        public bool HasCandidates => Candidates.Count > 0;
        public string NoBestText => One(Tr("Personne n'est encore noté sur cette période.", "لم يُقيَّم أحد بعد في هذه الفترة."));
        public string NoDroppedText => One(Tr("Personne n'a baissé depuis la dernière évaluation.", "لم ينخفض أحد منذ آخر تقييم."));
        public string NoCandidateText => One(Tr("Aucun candidat pour l'instant : il faut « Très bien » ou « Excellent ».", "لا يوجد مرشح حاليا: يلزم « جيد جدا » أو « ممتاز »."));
        public string SaveText => One(Tr("Enregistrer les notes", "حفظ العلامات"));

        // ------------------------------------------------------------------ result of the selected employee

        public QuickRowViewModel Selected
        {
            get => _selected;
            set
            {
                if (!Set(ref _selected, value)) return;
                Raise(nameof(HasSelected)); Raise(nameof(ResultTitle)); Raise(nameof(ResultTotal)); Raise(nameof(ResultVerdict));
                Raise(nameof(ResultRank)); Raise(nameof(ResultChange));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool HasSelected => _selected != null;
        public string ResultTitle => _selected == null ? string.Empty : _selected.Name + (string.IsNullOrWhiteSpace(_selected.Row.Poste) ? string.Empty : " — " + _selected.Row.Poste);
        public string ResultTotal => _selected?.Row.Total == null || !_selected.Row.Done
            ? One(Tr("Pas encore noté sur tous les critères.", "لم يُقيَّم بعد في كل المعايير."))
            : One(string.Format(Fr, Tr("Note : {0} sur 5", "العلامة: {0} من 5"), Five(_selected.Row.Total.Value)));
        public string ResultVerdict => _selected?.Row.Done == true ? Verdict(_selected.Row.Total.Value) : string.Empty;
        public string ResultRank => _selected?.Row.Rank == null ? string.Empty
            : One(string.Format(Fr, Tr("{0}e sur {1} employés notés dans cette période.", "الترتيب {0} من {1} موظفا مُقيَّما في هذه الفترة."), _selected.Row.Rank, _board?.DoneCount ?? 0));
        public string ResultChange => _selected?.Row.Done != true ? string.Empty : Change(_selected.Row);

        // ------------------------------------------------------------------ words

        public static string Word(int mark)
        {
            switch (mark)
            {
                case 1: return One(Tr("Faible", "ضعيف"));
                case 2: return One(Tr("Passable", "مقبول"));
                case 3: return One(Tr("Bien", "جيد"));
                case 4: return One(Tr("Très bien", "جيد جدا"));
                case 5: return One(Tr("Excellent", "ممتاز"));
                default: return string.Empty;
            }
        }

        private static string Word5Fr(int mark) => mark == 1 ? "Faible" : mark == 2 ? "Passable" : mark == 3 ? "Bien" : mark == 4 ? "Très bien" : mark == 5 ? "Excellent" : string.Empty;

        /// <summary>The 0-100 total as the customer reads it: out of 5, one decimal.</summary>
        public static string Five(decimal total) => Math.Round(total / 20m, 1, MidpointRounding.AwayFromZero).ToString("0.0", Fr);

        /// <summary>« 4,4 / 5 » in French, « 4,4 من 5 » in Arabic (a slash flips right to left).</summary>
        public static string Out5(decimal total) => Five(total) + Tr(" / 5", " من 5");

        public static string BandWord(decimal total, bool french = false)
        {
            if (french) return total >= 90m ? "Excellent" : total >= 75m ? "Très bien" : total >= 60m ? "Bien" : total >= 45m ? "Passable" : "Faible";
            if (total >= 90m) return One(Tr("Excellent", "ممتاز"));
            if (total >= 75m) return One(Tr("Très bien", "جيد جدا"));
            if (total >= 60m) return One(Tr("Bien", "جيد"));
            if (total >= 45m) return One(Tr("Passable", "مقبول"));
            return One(Tr("Faible", "ضعيف"));
        }

        public static string Verdict(decimal total, bool french = false)
        {
            Func<string, string, string> V = (fr, ar) => french ? fr : Tr(fr, ar);
            return total >= 90m ? V("Excellent travail : un exemple pour l'équipe.", "عمل ممتاز: قدوة للفريق.")
                : total >= 75m ? V("Très bon travail : peut prendre plus de responsabilités.", "عمل جيد جدا: يستطيع تحمل مسؤوليات أكبر.")
                : total >= 60m ? V("Bon travail : fait ce qui est attendu de lui.", "عمل جيد: يقوم بما هو مطلوب منه.")
                : total >= 45m ? V("Travail moyen : à suivre et à aider sur ses points faibles.", "عمل متوسط: يحتاج متابعة ومساعدة في نقاط ضعفه.")
                : V("Travail insuffisant : un entretien est nécessaire.", "عمل غير كاف: يلزم لقاء معه.");
        }

        private static string Change(QuickRow r, bool french = false)
        {
            if (!r.PreviousTotal.HasValue)
                return french ? "Première évaluation." : One(Tr("Première évaluation.", "أول تقييم."));
            decimal d = Math.Round((r.Total.Value - r.PreviousTotal.Value) / 20m, 1, MidpointRounding.AwayFromZero);
            string fr = d > 0 ? string.Format(Fr, "En progrès : +{0} depuis « {1} » ({2} sur 5).", d.ToString("0.0", Fr), r.PreviousPeriodName, Five(r.PreviousTotal.Value))
                : d < 0 ? string.Format(Fr, "En baisse : {0} depuis « {1} » ({2} sur 5).", d.ToString("0.0", Fr), r.PreviousPeriodName, Five(r.PreviousTotal.Value))
                : string.Format(Fr, "Stable depuis « {0} » ({1} sur 5).", r.PreviousPeriodName, Five(r.PreviousTotal.Value));
            if (french) return fr;
            string ar = d > 0 ? string.Format(Fr, "في تحسن: +{0} منذ « {1} » ({2} من 5).", d.ToString("0.0", Fr), r.PreviousPeriodName, Five(r.PreviousTotal.Value))
                : d < 0 ? string.Format(Fr, "في تراجع: {0} منذ « {1} » ({2} من 5).", d.ToString("0.0", Fr), r.PreviousPeriodName, Five(r.PreviousTotal.Value))
                : string.Format(Fr, "مستقر منذ « {0} » ({1} من 5).", r.PreviousPeriodName, Five(r.PreviousTotal.Value));
            return Tr(fr, ar);
        }

        // ------------------------------------------------------------------ loading

        public void SetCompany(long companyId)
        {
            _companyId = companyId;
            if (companyId <= 0) return;
            _loading = true;
            Periods.Clear();
            foreach (PeriodChoice p in PeriodChoice.Build(_services.Performance.GetPeriods(companyId), DateTime.Today)) Periods.Add(p);
            PeriodChoice keep = _period == null ? null : Periods.FirstOrDefault(p => p.Start == _period.Start && p.End == _period.End);
            _period = keep ?? Periods.FirstOrDefault(p => p.IsDefault) ?? Periods.FirstOrDefault();
            Raise(nameof(SelectedPeriod));
            _loading = false;
            LoadBoard();
        }

        private void LoadBoard()
        {
            if (_period == null || _companyId <= 0) return;
            Result<long> id = _services.Performance.EnsurePeriod(_companyId, _period.Name, _period.Cadence, _period.Start, _period.End);
            if (id.IsFailure) { Message = One(id.Error); return; }
            _period.Id = id.Value;
            long keepSelected = _selected?.Row.EmployeeId ?? 0;
            _board = _services.Performance.GetQuickBoard(id.Value);
            Criteria.Clear();
            foreach (string c in _board.Criteria) Criteria.Add(UiNames.Criterion(c));

            _loading = true;
            string dep = _department;
            Departments.Clear();
            Departments.Add(AllDepartments);
            foreach (string d in _board.Rows.Select(r => r.Department).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d))
                Departments.Add(d);
            _department = Departments.Contains(dep) ? dep : AllDepartments;
            Raise(nameof(SelectedDepartment));
            _loading = false;

            Filter();
            Selected = Rows.FirstOrDefault(r => r.Row.EmployeeId == keepSelected);
            BuildDecisions();
        }

        private static string AllDepartments => One(Tr("Toute l'entreprise", "كل المؤسسة"));

        private void Filter()
        {
            Rows.Clear();
            MarkCell.ResetWords(); // the words follow the program's language
            if (_board == null) return;
            foreach (QuickRow r in _board.Rows.Where(r => _department == null || _department == AllDepartments || string.Equals(r.Department, _department, StringComparison.OrdinalIgnoreCase)))
                Rows.Add(new QuickRowViewModel(r, _board.Criteria.Count, this));
            Raise(nameof(HasRows)); Raise(nameof(NoEmployees));
        }

        private void BuildDecisions()
        {
            Best.Clear(); Dropped.Clear(); Candidates.Clear();
            List<QuickRow> done = _board.Rows.Where(r => r.Done && r.Total.HasValue).ToList();
            int n = 0;
            foreach (QuickRow r in done.OrderByDescending(r => r.Total).Take(5))
                Best.Add(string.Format(Fr, "{0}. {1} — {2}", ++n, r.EmployeeName, Out5(r.Total.Value)));
            foreach (QuickRow r in done.Where(r => r.PreviousTotal.HasValue && r.Total.Value <= r.PreviousTotal.Value - 5m).OrderBy(r => r.Total - r.PreviousTotal))
                Dropped.Add(One(string.Format(Fr, Tr("{0} — {1} sur 5 (avant {2})", "{0} — {1} من 5 (قبل {2})"), r.EmployeeName, Five(r.Total.Value), Five(r.PreviousTotal.Value))));
            foreach (QuickRow r in done.Where(r => r.Total.Value >= 75m).OrderByDescending(r => r.Total))
                Candidates.Add(new QuickRowViewModel(r, _board.Criteria.Count, this));
            Raise(nameof(HasBest)); Raise(nameof(HasDropped)); Raise(nameof(HasCandidates));
        }

        // ------------------------------------------------------------------ actions

        internal void RowChanged() => CommandManager.InvalidateRequerySuggested();

        private void Save()
        {
            if (_period?.Id == null) return;
            int saved = 0;
            var problems = new List<string>();
            foreach (QuickRowViewModel r in Rows.Where(r => r.Dirty).ToList())
            {
                Result<long> res = _services.Performance.SaveQuickMarks(_period.Id.Value, r.Row.EmployeeId, r.Marks.Select(m => m.Value).ToList(), null);
                if (res.IsSuccess) saved++;
                else problems.Add(r.Name + " : " + One(res.Error));
            }
            QuickRowViewModel was = _selected ?? Rows.FirstOrDefault(r => r.Dirty);
            long keep = was?.Row.EmployeeId ?? 0;
            LoadBoard();
            Selected = Rows.FirstOrDefault(r => r.Row.EmployeeId == keep) ?? Selected;
            string head = One(string.Format(Fr, Tr("{0} employé(s) noté(s). Cliquez sur un nom pour voir son résultat et imprimer sa fiche.", "تم تقييم {0} موظف. اضغط على اسم لترى نتيجته وتطبع بطاقته."), saved));
            Message = problems.Count == 0 ? head : head + Environment.NewLine + string.Join(Environment.NewLine, problems);
        }

        private void StartEdit()
        {
            CriteriaEdit.Clear();
            foreach (string c in _services.Performance.GetQuickCriteria(_companyId)) CriteriaEdit.Add(new CriterionEdit(c, this));
            Editing = true;
        }

        private void SaveCriteria()
        {
            Result r = _services.Performance.SaveQuickCriteria(_companyId, CriteriaEdit.Select(c => c.Name).ToList());
            if (r.IsFailure) { Message = One(r.Error); return; }
            Editing = false;
            LoadBoard();
            Message = One(Tr("Critères enregistrés. Les évaluations déjà faites gardent leurs notes.", "تم حفظ المعايير. التقييمات السابقة تحتفظ بعلاماتها."));
        }

        internal void Promote(QuickRowViewModel row)
        {
            if (row.Row.EvaluationId == null) return;
            _services.Performance.SetPromotionMark(_companyId, row.Row.EvaluationId.Value, row.PostAvailable, row.Aptitude);
        }

        private void Print()
        {
            QuickRow r = _selected?.Row;
            if (r == null || !r.Done) return;
            var m = BuildSheet(r);
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PDF (*.pdf)|*.pdf",
                FileName = "Evaluation " + Safe(r.EmployeeName) + " " + Safe(_board.PeriodName) + ".pdf"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                Document.Create(new Documents.QuickEvaluationSheetDocument(m).Compose).GeneratePdf(dlg.FileName);
                Message = One(Tr("La fiche est enregistrée. Elle s'ouvre pour l'impression ; faites-la signer et rangez-la dans le dossier de l'employé.", "تم حفظ البطاقة. تفتح للطباعة؛ وقّعها مع الموظف وضعها في ملفه."));
                try { OptiPaie.Desktop.Common.ShellOpen.Start(dlg.FileName); } catch (Exception) { }
            }
            catch (Exception ex) { Dialogs.ErrorWithLog(Tr("La fiche n'a pas pu être créée. Fermez le fichier s'il est ouvert, puis réessayez.", "تعذّر إنشاء البطاقة. أغلق الملف إن كان مفتوحا ثم أعد المحاولة."), ex); }
        }

        public Documents.QuickEvaluationSheetModel BuildSheet(QuickRow r)
        {
            var m = new Documents.QuickEvaluationSheetModel
            {
                CompanyName = _services.CompanyContext.Active?.NameFr,
                EmployeeName = r.EmployeeName,
                Poste = r.Poste,
                Department = r.Department,
                PeriodName = _board.PeriodName,
                DateText = DateTime.Today.ToString("dd/MM/yyyy", Fr),
                TotalText = "Note globale : " + Five(r.Total.Value) + " / 5 — " + BandWord(r.Total.Value, french: true),
                VerdictText = Verdict(r.Total.Value, french: true),
                RankText = r.Rank.HasValue ? string.Format(Fr, "Classement : {0}e sur {1} employés notés dans cette période.", r.Rank, _board.DoneCount) : null,
                ChangeText = Change(r, french: true)
            };
            if (r.Marks != null)
                for (int i = 0; i < _board.Criteria.Count && i < r.Marks.Length; i++)
                    m.Lines.Add(new[] { _board.Criteria[i], r.Marks[i].HasValue ? r.Marks[i] + " / 5" : "—", r.Marks[i].HasValue ? Word5Fr(r.Marks[i].Value) : string.Empty });
            return m;
        }

        private static string Safe(string s) => new string((s ?? string.Empty).Select(ch => System.IO.Path.GetInvalidFileNameChars().Contains(ch) ? '-' : ch).ToArray());
    }

    /// <summary>A period the customer can pick: one that exists, or this month / quarter / year (made on first use).</summary>
    public sealed class PeriodChoice
    {
        public long? Id { get; set; }
        public string Name { get; set; }
        public PeriodCadence Cadence { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public bool IsDefault { get; set; }
        public override string ToString() => Name;

        public static List<PeriodChoice> Build(IEnumerable<PeriodSummary> existing, DateTime today)
        {
            CultureInfo fr = CultureInfo.GetCultureInfo("fr-FR");
            int q = (today.Month - 1) / 3;
            var qStart = new DateTime(today.Year, q * 3 + 1, 1);
            var list = new List<PeriodChoice>
            {
                new PeriodChoice { Name = "T" + (q + 1) + " " + today.Year, Cadence = PeriodCadence.Monthly, Start = qStart, End = qStart.AddMonths(3).AddDays(-1), IsDefault = true },
                new PeriodChoice { Name = fr.TextInfo.ToTitleCase(today.ToString("MMMM yyyy", fr)), Cadence = PeriodCadence.Monthly, Start = new DateTime(today.Year, today.Month, 1), End = new DateTime(today.Year, today.Month, 1).AddMonths(1).AddDays(-1) },
                new PeriodChoice { Name = "Année " + today.Year, Cadence = PeriodCadence.Yearly, Start = new DateTime(today.Year, 1, 1), End = new DateTime(today.Year, 12, 31) },
                new PeriodChoice { Name = "T" + (q == 0 ? 4 : q) + " " + (q == 0 ? today.Year - 1 : today.Year), Cadence = PeriodCadence.Monthly, Start = qStart.AddMonths(-3), End = qStart.AddDays(-1) }
            };
            foreach (PeriodSummary p in existing.OrderByDescending(p => p.EndDate))
            {
                PeriodChoice same = list.FirstOrDefault(c => c.Start == p.StartDate.Date && c.End == p.EndDate.Date);
                if (same != null) { same.Id = p.PeriodId; same.Name = p.Name; continue; }
                list.Add(new PeriodChoice { Id = p.PeriodId, Name = p.Name, Cadence = p.Cadence, Start = p.StartDate.Date, End = p.EndDate.Date });
            }
            return list;
        }
    }

    /// <summary>One 1-5 choice with its word under it.</summary>
    public sealed class MarkChoice
    {
        public MarkChoice(int? value) { Value = value; Text = value.HasValue ? value + " · " + QuickEvaluationViewModel.Word(value.Value) : "—"; }
        public int? Value { get; }
        public string Text { get; }
        public override string ToString() => Text;
    }

    public sealed class MarkCell : ObservableObject
    {
        private readonly QuickRowViewModel _row;
        private MarkChoice _choice;

        public MarkCell(int? value, QuickRowViewModel row)
        {
            _row = row;
            _choice = Choices.First(c => c.Value == value);
        }

        public static List<MarkChoice> Choices => _choices ?? (_choices = new List<MarkChoice> { new MarkChoice(null), new MarkChoice(1), new MarkChoice(2), new MarkChoice(3), new MarkChoice(4), new MarkChoice(5) });
        private static List<MarkChoice> _choices;
        internal static void ResetWords() => _choices = null;

        public List<MarkChoice> Items => Choices;
        public int? Value => _choice?.Value;

        public MarkChoice Choice
        {
            get => _choice;
            set { if (Set(ref _choice, value)) _row.MarkChanged(); }
        }
    }

    public sealed class QuickRowViewModel : ObservableObject
    {
        private readonly QuickEvaluationViewModel _vm;
        private bool _post, _aptitude;

        public QuickRowViewModel(QuickRow row, int criteria, QuickEvaluationViewModel vm)
        {
            Row = row;
            _vm = vm;
            _post = row.PostAvailable;
            _aptitude = row.Aptitude;
            if (row.Marks != null) foreach (int? m in row.Marks) Marks.Add(new MarkCell(m, this));
        }

        public QuickRow Row { get; }
        public string Name => Row.EmployeeName;
        public ObservableCollection<MarkCell> Marks { get; } = new ObservableCollection<MarkCell>();
        public bool Editable => !Row.OtherGrid;
        public bool OtherGrid => Row.OtherGrid;
        public string OtherGridText => QuickEvaluationViewModel.One(QuickEvaluationViewModel.Tr("Évalué avec la grille détaillée (onglet « Évaluations »)", "مُقيَّم بالشبكة المفصلة (تبويب « التقييمات »)"));
        public bool Dirty { get; private set; }

        public string TotalText
        {
            get
            {
                List<int> given = Marks.Where(m => m.Value.HasValue).Select(m => m.Value.Value).ToList();
                if (Row.OtherGrid) return Row.Total.HasValue ? QuickEvaluationViewModel.Out5(Row.Total.Value) : "—";
                if (given.Count == 0) return "—";
                return QuickEvaluationViewModel.Out5((decimal)given.Average() * 20m);
            }
        }

        public string WordText
        {
            get
            {
                if (Row.OtherGrid) return Row.Total.HasValue ? QuickEvaluationViewModel.BandWord(Row.Total.Value) : string.Empty;
                if (Marks.Count == 0 || Marks.Any(m => !m.Value.HasValue)) return Marks.Any(m => m.Value.HasValue) ? QuickEvaluationViewModel.One(QuickEvaluationViewModel.Tr("Incomplet", "ناقص")) : string.Empty;
                return QuickEvaluationViewModel.BandWord((decimal)Marks.Average(m => m.Value.Value) * 20m);
            }
        }

        public string ChoiceText => Row.Total.HasValue ? QuickEvaluationViewModel.Out5(Row.Total.Value) + " — " + QuickEvaluationViewModel.BandWord(Row.Total.Value) : string.Empty;

        public bool PostAvailable
        {
            get => _post;
            set { if (Set(ref _post, value)) { _vm.Promote(this); Raise(nameof(Ready)); Raise(nameof(ReadyText)); } }
        }

        public bool Aptitude
        {
            get => _aptitude;
            set { if (Set(ref _aptitude, value)) { _vm.Promote(this); Raise(nameof(Ready)); Raise(nameof(ReadyText)); } }
        }

        public bool Ready => _post && _aptitude;
        public string ReadyText => Ready ? QuickEvaluationViewModel.One(QuickEvaluationViewModel.Tr("Prêt pour une promotion", "جاهز للترقية")) : string.Empty;
        public string PostText => QuickEvaluationViewModel.One(QuickEvaluationViewModel.Tr("Poste disponible", "منصب شاغر"));
        public string AptitudeText => QuickEvaluationViewModel.One(QuickEvaluationViewModel.Tr("Aptitude confirmée", "الكفاءة مؤكدة"));

        internal void MarkChanged()
        {
            Dirty = true;
            Raise(nameof(TotalText)); Raise(nameof(WordText));
            _vm.RowChanged();
        }
    }

    public sealed class CriterionEdit : ObservableObject
    {
        private string _name;
        public CriterionEdit(string name, QuickEvaluationViewModel vm) { _name = name; Vm = vm; }
        public QuickEvaluationViewModel Vm { get; }
        public string Name { get => _name; set => Set(ref _name, value); }
    }
}
