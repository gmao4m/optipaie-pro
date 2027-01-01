using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Search;

namespace OptiPaie.Services.Search
{
    public interface IGlobalSearchService
    {
        /// <summary>Everything that matches <paramref name="query"/> in one company, grouped by kind. Never throws.</summary>
        SearchResult Search(long companyId, string query, CancellationToken token = default(CancellationToken));

        /// <summary>Forget the people kept in memory (after an employee is added, renamed or deleted).</summary>
        void Invalidate();

        /// <summary>Reads the company's people ahead, off the screen thread, so the first search the customer types is as fast as the others.</summary>
        void Warm(long companyId);
    }

    /// <summary>
    /// 1.73.0 — the search box at the top of the window. The company's people are read once (one light query) and kept
    /// 30 seconds, so typing never waits on the disk; their payslips, contracts, leaves, loans and certificates come in
    /// ONE indexed query for the people found. Read-only: it changes nothing.
    /// </summary>
    public sealed class GlobalSearchService : IGlobalSearchService
    {
        private const int MaxPeople = 8, ItemsForPeople = 3, MaxPerKind = 6;
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static readonly string[] MonthsFr = { "janvier", "fevrier", "mars", "avril", "mai", "juin", "juillet", "aout", "septembre", "octobre", "novembre", "decembre" };
        private static readonly string[] MonthsFrShow = { "janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre" };
        private static readonly string[] MonthsAr = { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

        private readonly IUnitOfWorkFactory _uow;
        private readonly object _gate = new object();
        private long _cachedCompany = -1;
        private DateTime _cachedAt;
        private List<Person> _people;

        public GlobalSearchService(IUnitOfWorkFactory uow) { _uow = uow; }

        /// <summary>For the tests: how long the people stay in memory.</summary>
        public TimeSpan KeepFor { get; set; } = TimeSpan.FromSeconds(30);

        public void Invalidate() { lock (_gate) { _people = null; _cachedCompany = -1; } }

        public void Warm(long companyId)
        {
            try { Search(companyId, "a"); } catch (Exception) { /* a warm-up never matters */ }
        }

        private sealed class Person
        {
            public SearchPersonRow Row;
            public string Names;      // folded « last first last-ar first-ar »
            public string Skeletons;  // the consonant skeleton of each name, space separated
            public string Digits;     // nss + national id, digits only
            public string Extra;      // folded department and job
            public string DisplayFr => ((Row.LastNameFr ?? "") + " " + (Row.FirstNameFr ?? "")).Trim();
            public string DisplayAr
            {
                get
                {
                    string ar = ((Row.LastNameAr ?? "") + " " + (Row.FirstNameAr ?? "")).Trim();
                    return ar.Length > 0 ? ar : DisplayFr;
                }
            }
        }

        private List<Person> People(long companyId)
        {
            lock (_gate)
            {
                if (_people != null && _cachedCompany == companyId && DateTime.UtcNow - _cachedAt < KeepFor) return _people;
            }
            List<SearchPersonRow> rows;
            using (IUnitOfWork u = _uow.Create())
            {
                ISearchRepository repo = (u as IHasSearch)?.Search;
                rows = repo == null ? new List<SearchPersonRow>() : repo.People(companyId).ToList();
            }
            var list = rows.Select(r => new Person
            {
                Row = r,
                Names = SearchText.Fold(string.Join(" ", r.LastNameFr, r.FirstNameFr, r.LastNameAr, r.FirstNameAr)),
                Skeletons = string.Join(" ", new[] { r.LastNameFr, r.FirstNameFr, r.LastNameAr, r.FirstNameAr }
                                              .Where(n => !string.IsNullOrWhiteSpace(n))
                                              .SelectMany(n => SearchText.Words(SearchText.Fold(n)))
                                              .Select(SearchText.Skeleton).Where(k => k.Length > 0)),
                Digits = SearchText.Digits(r.Nss) + " " + SearchText.Digits(r.NationalId),
                Extra = SearchText.Fold((r.Department ?? "") + " " + (r.Poste ?? ""))
            }).ToList();
            lock (_gate) { _people = list; _cachedCompany = companyId; _cachedAt = DateTime.UtcNow; }
            return list;
        }

        public SearchResult Search(long companyId, string query, CancellationToken token = default(CancellationToken))
        {
            var sw = Stopwatch.StartNew();
            var result = new SearchResult { Query = query };
            try
            {
                string folded = SearchText.Fold(query);
                if (folded.Length == 0) return result;
                string[] words = SearchText.Words(folded);
                string digits = SearchText.Digits(query);
                bool numberQuery = digits.Length >= 4 && digits.Length >= folded.Replace(" ", "").Length - 1;
                var hits = new List<SearchHit>();

                // 1. people: names in any order, partial, no accents; numbers; Arabic / French spelling; department or job
                List<Person> people = People(companyId);
                token.ThrowIfCancellationRequested();
                string[] skel = words.Select(SearchText.Skeleton).ToArray();
                var scored = new List<(Person P, int S)>();
                foreach (Person p in people)
                {
                    int s = SearchText.Score(words, p.Names);
                    if (s == 0 && numberQuery && p.Digits.Contains(digits)) s = 30 + digits.Length;
                    if (s == 0 && skel.All(k => k.Length >= 2) && skel.Length > 0)
                    {
                        string[] mine = p.Skeletons.Split(' ');
                        if (skel.All(k => mine.Any(m => m.StartsWith(k, StringComparison.Ordinal) || (k.Length >= 3 && m == k)))) s = 6;
                    }
                    if (s == 0)
                    {
                        int e = SearchText.Score(words, p.Extra);
                        if (e > 0) s = Math.Max(1, e / 4);
                    }
                    if (s > 0) scored.Add((p, s + (p.Row.IsActive ? 2 : 0)));
                }
                var found = scored.OrderByDescending(x => x.S).ThenBy(x => x.P.DisplayFr, StringComparer.OrdinalIgnoreCase).Take(MaxPeople).ToList();
                foreach (var (p, s) in found)
                {
                    string where = string.Join(" · ", new[] { p.Row.Department, p.Row.Poste }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    bool gone = !p.Row.IsActive || p.Row.ExitDate.HasValue;
                    hits.Add(new SearchHit
                    {
                        Kind = SearchKind.Employee, Section = "employees", EmployeeId = p.Row.Id, ItemId = p.Row.Id, Score = s,
                        TitleFr = p.DisplayFr, TitleAr = p.DisplayAr,
                        DetailFr = (where.Length > 0 ? where : "Employé") + (gone ? " · parti" : string.Empty),
                        DetailAr = (where.Length > 0 ? where : "موظف") + (gone ? " · غادر" : string.Empty)
                    });
                }

                token.ThrowIfCancellationRequested();
                // 2. what belongs to the best people found, plus references typed directly
                var names = people.ToDictionary(p => p.Row.Id);
                List<SearchItemRow> items;
                using (IUnitOfWork u = _uow.Create())
                {
                    ISearchRepository repo = (u as IHasSearch)?.Search;
                    items = new List<SearchItemRow>();
                    if (repo != null)
                    {
                        var top = found.Take(ItemsForPeople).Select(x => x.P.Row.Id).ToList();
                        items.AddRange(repo.ItemsOf(companyId, top));
                        if (!numberQuery || folded.Any(char.IsLetter))
                            foreach (SearchItemRow r in repo.ByReference(companyId, query.Trim()))
                                if (!items.Any(i => i.Kind == r.Kind && i.Id == r.Id)) items.Add(r);
                        // 3. a month: « novembre 2026 », « 11/2026 », « نوفمبر »
                        var (y, m) = MonthOf(folded);
                        if (m > 0)
                            foreach (SearchItemRow r in repo.RunMonths(companyId).Where(r => r.Month == m && (y == 0 || r.Year == y)).OrderByDescending(r => r.Year).Take(3))
                                hits.Add(new SearchHit
                                {
                                    Kind = SearchKind.Period, Section = "payroll", Year = r.Year, Month = r.Month, ItemId = r.Id, Score = 50,
                                    TitleFr = "Paie de " + MonthsFrShow[r.Month - 1] + " " + r.Year, TitleAr = "أجور " + MonthsAr[r.Month - 1] + " " + r.Year,
                                    DetailFr = ((int)r.Amount) + " bulletins", DetailAr = ((int)r.Amount) + " كشف"
                                });
                    }
                }
                foreach (var g in items.GroupBy(i => i.Kind))
                {
                    IEnumerable<SearchItemRow> ordered = g.Key == 2 ? g.OrderByDescending(i => i.Year * 100 + i.Month)
                                                       : g.Key == 5 ? g.OrderByDescending(i => i.Year * 100 + i.Month)
                                                       : g.OrderByDescending(i => i.Date1 ?? DateTime.MinValue);
                    foreach (SearchItemRow r in ordered.Take(MaxPerKind))
                    {
                        names.TryGetValue(r.EmployeeId, out Person who);
                        hits.Add(Item(r, who?.DisplayFr ?? string.Empty, who?.DisplayAr ?? string.Empty));
                    }
                }
                result.Hits = hits.OrderBy(h => (int)h.Kind == 7 ? 1 : (int)h.Kind).ThenByDescending(h => h.Score).ToList();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { result.Error = ex.GetType().Name + ": " + ex.Message; /* the search never breaks the window */ }
            result.Milliseconds = sw.ElapsedMilliseconds;
            return result;
        }

        private static SearchHit Item(SearchItemRow r, string whoFr, string whoAr)
        {
            var h = new SearchHit { Kind = (SearchKind)r.Kind, EmployeeId = r.EmployeeId, ItemId = r.Id, Year = r.Year, Month = r.Month, Score = 0 };
            string d1 = r.Date1?.ToString("dd/MM/yyyy", Fr), d2 = r.Date2?.ToString("dd/MM/yyyy", Fr);
            string money = r.Amount.ToString("N2", Fr) + " DA";
            switch (h.Kind)
            {
                case SearchKind.Payslip:
                    h.Section = "payroll";
                    h.TitleFr = "Bulletin " + MonthsFrShow[Clamp(r.Month)] + " " + r.Year; h.TitleAr = "كشف راتب " + MonthsAr[Clamp(r.Month)] + " " + r.Year;
                    h.DetailFr = whoFr + " · net " + money; h.DetailAr = whoAr + " · الصافي " + money;
                    break;
                case SearchKind.Contract:
                    h.Section = "contracts";
                    string kind = r.Sub == 1 ? "CDI" : r.Sub == 2 ? "CDD" : "Contrat";
                    h.TitleFr = kind + (string.IsNullOrWhiteSpace(r.Reference) ? string.Empty : " · réf. " + r.Reference);
                    h.TitleAr = (r.Sub == 1 ? "عقد غير محدد المدة" : r.Sub == 2 ? "عقد محدد المدة" : "عقد") + (string.IsNullOrWhiteSpace(r.Reference) ? string.Empty : " · " + r.Reference);
                    h.DetailFr = whoFr + (d1 != null ? " · depuis le " + d1 : "") + (d2 != null ? " · jusqu'au " + d2 : "");
                    h.DetailAr = whoAr + (d1 != null ? " · من " + d1 : "") + (d2 != null ? " · إلى " + d2 : "");
                    break;
                case SearchKind.Leave:
                    h.Section = "leave";
                    h.TitleFr = "Congé du " + d1 + " au " + d2; h.TitleAr = "عطلة من " + d1 + " إلى " + d2;
                    h.DetailFr = whoFr + " · " + r.Amount.ToString("0.#", Fr) + " j"; h.DetailAr = whoAr + " · " + r.Amount.ToString("0.#", Fr) + " يوم";
                    break;
                case SearchKind.Loan:
                    h.Section = "loans";
                    h.TitleFr = (r.Sub == 2 ? "Avance " : "Prêt ") + money; h.TitleAr = (r.Sub == 2 ? "تسبيق " : "قرض ") + money;
                    string since = r.Month > 0 ? r.Month.ToString("00") + "/" + r.Year : string.Empty;
                    h.DetailFr = whoFr + (since.Length > 0 ? " · depuis " + since : ""); h.DetailAr = whoAr + (since.Length > 0 ? " · منذ " + since : "");
                    break;
                default:
                    h.Kind = SearchKind.Document; h.Section = "work_certificate";
                    h.TitleFr = "Attestation" + (string.IsNullOrWhiteSpace(r.Reference) ? "" : " · réf. " + r.Reference); h.TitleAr = "شهادة" + (string.IsNullOrWhiteSpace(r.Reference) ? "" : " · " + r.Reference);
                    h.DetailFr = whoFr + (d1 != null ? " · " + d1 : ""); h.DetailAr = whoAr + (d1 != null ? " · " + d1 : "");
                    break;
            }
            return h;
        }

        private static int Clamp(int m) => Math.Max(0, Math.Min(11, m - 1));

        /// <summary>« novembre 2026 », « nov 2026 », « 11/2026 », « نوفمبر 2026 » → (2026, 11); (0, 0) when no month.</summary>
        public static (int Year, int Month) MonthOf(string folded)
        {
            int year = 0, month = 0, number = 0;
            foreach (string w in SearchText.Words(folded))
            {
                if (w.Length == 4 && int.TryParse(w, out int yy) && yy >= 2000 && yy <= 2100) { year = yy; continue; }
                if (w.Length <= 2 && int.TryParse(w, out int nn) && nn >= 1 && nn <= 12) { number = nn; continue; }
                for (int i = 0; i < 12 && month == 0; i++)
                {
                    string fr = SearchText.Fold(MonthsFr[i]), ar = SearchText.Fold(MonthsAr[i]);
                    if ((w.Length >= 3 && fr.StartsWith(w, StringComparison.Ordinal)) || w == ar) month = i + 1;
                }
            }
            if (month == 0 && number > 0 && year > 0) month = number; // « 11/2026 »
            return month == 0 ? (0, 0) : (year, month);
        }
    }
}
