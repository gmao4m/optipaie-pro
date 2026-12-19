using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.57.0 — decides which employee a device user is. LAW 4: it may ask, it may never guess wrong.
    ///
    ///   Level 1 CERTAIN (automatic)    : a link the user already confirmed, the same card, or the device
    ///                                    number = the employee's number AND the name agrees.
    ///   Level 2 VERY STRONG (automatic): the normalised names are equal, in either order (or equal through a
    ///                                    spelling / truncation the user already confirmed once).
    ///   Level 3 LIKELY (proposed)      : the device name is the beginning of the employee's name (truncation),
    ///                                    or the Arabic name / another spelling reads the same — ONLY when there
    ///                                    is exactly one such candidate.
    ///   Level 4 AMBIGUOUS (user picks) : two or more are close, or nothing is close.
    ///
    /// RULE ABOVE ALL: when the best candidate is not clearly better than the second (gap &lt; <see cref="Gap"/>),
    /// it is level 4. A near-tie is never resolved automatically.
    /// </summary>
    public sealed class NameMatcher
    {
        /// <summary>The best candidate must beat the second by at least this much, or it is a near-tie.</summary>
        public const double Gap = 0.15;
        /// <summary>A second candidate at or above this score is « close »: no level-3 proposal then.</summary>
        public const double Close = 0.6;

        public sealed class Person
        {
            public long Id { get; set; }
            public string LastFr { get; set; }
            public string FirstFr { get; set; }
            public string LastAr { get; set; }
            public string FirstAr { get; set; }
            public bool Active { get; set; } = true;
            public string Display => ((LastFr ?? "") + " " + (FirstFr ?? "")).Trim() is string s && s.Length > 0 ? s : ((LastAr ?? "") + " " + (FirstAr ?? "")).Trim();
        }

        /// <summary>What the user taught us, per company. Never asks the same thing twice.</summary>
        public sealed class Learned
        {
            /// <summary>Source key → the length at which that device cuts names (learned from one confirmed truncation).</summary>
            public Dictionary<string, int> CutLength { get; set; } = new Dictionary<string, int>();
            /// <summary>Spelling pairs the user confirmed (normalised): « MOHAMAD » ≡ « MOHAMED ».</summary>
            public List<string[]> Pairs { get; set; } = new List<string[]>();
            /// <summary>« Ce n'est pas lui »: source|number|employee the user refused, for ever.</summary>
            public List<string> Rejected { get; set; } = new List<string>();
        }

        public static string RejectKey(string sourceKey, string number, long employeeId) =>
            (sourceKey ?? string.Empty).Trim().ToLowerInvariant() + "|" + (number ?? string.Empty).Trim().ToLowerInvariant() + "|" + employeeId.ToString(CultureInfo.InvariantCulture);

        private readonly List<Person> _people;
        private readonly List<ClockLink> _links;
        private readonly Learned _learned;
        private readonly Dictionary<long, Forms> _forms;

        public NameMatcher(IEnumerable<Person> people, IEnumerable<ClockLink> links, Learned learned)
        {
            _people = (people ?? Enumerable.Empty<Person>()).ToList();
            _links = (links ?? Enumerable.Empty<ClockLink>()).ToList();
            _learned = learned ?? new Learned();
            _forms = _people.ToDictionary(p => p.Id, p => new Forms(p, _learned));
        }

        public List<MatchVerdict> MatchAll(string sourceKey, IEnumerable<ClockUser> users)
        {
            List<MatchVerdict> all = (users ?? Enumerable.Empty<ClockUser>()).Select(u => Match(sourceKey, u)).ToList();

            // Two device users must never land on the same employee by themselves: when several point to one
            // employee (or one points to an employee already linked to another number of this device), every
            // one of them that the user did not confirm goes back to level 4.
            var linkedHere = _links.Where(l => !l.Ignored && l.EmployeeId.HasValue && SameText(l.SourceKey, sourceKey))
                                   .ToLookup(l => l.EmployeeId.Value, l => (l.UserNumber ?? string.Empty).Trim());
            foreach (var group in all.Where(v => !v.Ignored && v.EmployeeId.HasValue).GroupBy(v => v.EmployeeId.Value))
            {
                var list = group.ToList();
                bool takenByOther = linkedHere[group.Key].Any(n => list.All(v => !SameText(v.User.Number, n)));
                if (list.Count < 2 && !takenByOther) continue;
                foreach (MatchVerdict v in list)
                {
                    if (v.Reason == MatchReason.AlreadyLinked) continue;
                    v.Level = MatchLevel.Ambiguous;
                    v.Reason = MatchReason.NearTie;
                    v.EmployeeId = null;
                }
            }
            return all;
        }

        public MatchVerdict Match(string sourceKey, ClockUser user) => AskWhenCut(sourceKey, user, Decide(sourceKey, user));

        /// <summary>
        /// 1.64.4 — a name CUT by the device is never linked by itself, whatever else agrees (same number, same badge,
        /// the cut length learned from another name, the same cut name on another door): « BOUZIDI MOHAMED AMI » is
        /// both « BOUZIDI Mohamed Amine » and « BOUZIDI Mohamed Amir », and a wrong link sends one worker's attendance
        /// to another worker's payslip. It is proposed; only a link a PERSON confirmed for this device number is
        /// followed. A link an earlier version made by itself on a cut name is asked once more for the same reason.
        /// </summary>
        private MatchVerdict AskWhenCut(string sourceKey, ClockUser user, MatchVerdict v)
        {
            if (!v.IsAutomatic || !IsCut(user.Name, v.EmployeeId.Value)) return v;
            if (v.Reason == MatchReason.AlreadyLinked
                && _links.Any(l => l.ByUser && !l.Ignored && l.EmployeeId == v.EmployeeId && SameText(l.SourceKey, sourceKey) && SameText(l.UserNumber, user.Number))) return v;
            v.Level = MatchLevel.Likely;
            if (v.Reason != MatchReason.SameNamePairConfirmed && v.Reason != MatchReason.TruncatedLearned) v.Reason = MatchReason.Truncated;
            return v;
        }

        /// <summary>True when the device's name is only the beginning of this employee's name (Latin or Arabic, either order).</summary>
        private bool IsCut(string deviceName, long employeeId)
        {
            if (!_forms.TryGetValue(employeeId, out Forms f)) return false;
            string raw = (deviceName ?? string.Empty).Trim();
            if (HasArabic(raw)) return Cut(ArabicText(raw), f.ArabicTextLF, f.ArabicTextFL);
            if (f.LatinLF.Length == 0)
            {
                string ds = Skeleton(raw);
                return Cut(ds, f.ArabicLF, f.ArabicFL) && Cut(ds, f.ArabicLF2, f.ArabicFL2);
            }
            return Cut(Normalize(raw), f.LatinLF, f.LatinFL) || Cut(Canonical(raw), f.CanonLF, f.CanonFL);
        }

        private static bool Cut(string d, string lastFirst, string firstLast) =>
            d.Length > 0 && d != lastFirst && d != firstLast
            && (lastFirst.StartsWith(d, StringComparison.Ordinal) || firstLast.StartsWith(d, StringComparison.Ordinal));

        private MatchVerdict Decide(string sourceKey, ClockUser user)
        {
            var v = new MatchVerdict { User = user, Level = MatchLevel.Ambiguous, Reason = MatchReason.NothingClose };
            string number = (user.Number ?? string.Empty).Trim();
            string deviceNorm = Normalize(user.Name);

            // ---- what the user already decided, for ever
            ClockLink own = _links.FirstOrDefault(l => SameText(l.SourceKey, sourceKey) && SameText(l.UserNumber, number));
            if (own != null)
            {
                if (own.Ignored) { v.Ignored = true; v.Reason = MatchReason.Ignored; return v; }
                if (own.EmployeeId.HasValue && _forms.ContainsKey(own.EmployeeId.Value))
                {
                    // Re-checked before every import: the same number now carrying ANOTHER name (the device
                    // reused the number for a new person) is asked again, never followed blindly.
                    string was = Normalize(own.DeviceName);
                    if (was.Length == 0 || deviceNorm.Length == 0 || was == deviceNorm || was.StartsWith(deviceNorm, StringComparison.Ordinal) || deviceNorm.StartsWith(was, StringComparison.Ordinal))
                        return Decide(v, own.EmployeeId.Value, MatchLevel.Certain, MatchReason.AlreadyLinked);
                    Person linked = _people.First(x => x.Id == own.EmployeeId.Value);
                    v.Candidates.Add(new MatchCandidate { EmployeeId = linked.Id, Display = linked.Display, Score = 0.5, Reason = MatchReason.NameChangedOnDevice });
                    v.Candidates.AddRange(_people.Where(p => p.Active && p.Id != linked.Id).Select(p => Score(sourceKey, user, p))
                                                 .Where(c => c.Score >= Close).OrderByDescending(c => c.Score).Take(5));
                    v.Reason = MatchReason.NameChangedOnDevice;
                    return v;
                }
            }

            // ---- « ce n'est pas lui »: this device user is never linked by itself again; the user chooses
            string rejectPrefix = RejectKey(sourceKey, number, 0);
            rejectPrefix = rejectPrefix.Substring(0, rejectPrefix.Length - 1);
            var rejected = new HashSet<long>((_learned.Rejected ?? new List<string>())
                .Where(k => k.StartsWith(rejectPrefix, StringComparison.Ordinal))
                .Select(k => long.TryParse(k.Substring(rejectPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ? id : 0L));
            if (rejected.Count > 0)
            {
                v.Candidates.AddRange(_people.Where(p => p.Active && !rejected.Contains(p.Id)).Select(p => Score(sourceKey, user, p))
                                             .Where(c => c.Score >= Close).OrderByDescending(c => c.Score).Take(5));
                v.Reason = MatchReason.RejectedByUser;
                return v;
            }

            // ---- the same person already linked on another door (same number AND same name)
            ClockLink other = _links.Where(l => !l.Ignored && l.EmployeeId.HasValue && SameText(l.UserNumber, number)
                                                && deviceNorm.Length > 0 && Normalize(l.DeviceName) == deviceNorm)
                                    .GroupBy(l => l.EmployeeId).Count() == 1
                ? _links.First(l => !l.Ignored && l.EmployeeId.HasValue && SameText(l.UserNumber, number) && Normalize(l.DeviceName) == deviceNorm)
                : null;
            if (other != null && _forms.ContainsKey(other.EmployeeId.Value))
                return Decide(v, other.EmployeeId.Value, MatchLevel.Certain, MatchReason.AlreadyLinkedOtherDevice);

            // ---- a badge already linked
            if (!string.IsNullOrWhiteSpace(user.Card))
            {
                var byCard = _links.Where(l => !l.Ignored && l.EmployeeId.HasValue && SameText(l.Card, user.Card)).Select(l => l.EmployeeId.Value).Distinct().ToList();
                if (byCard.Count == 1 && _forms.ContainsKey(byCard[0]))
                    return Decide(v, byCard[0], MatchLevel.Certain, MatchReason.SameCard);
            }

            // ---- a name pair the user confirmed (survives a device reset that renumbered everyone)
            if (deviceNorm.Length > 0)
            {
                var byName = _links.Where(l => !l.Ignored && l.ByUser && l.EmployeeId.HasValue && Normalize(l.DeviceName) == deviceNorm)
                                   .Select(l => l.EmployeeId.Value).Distinct().ToList();
                if (byName.Count == 1 && _forms.ContainsKey(byName[0]) && !SecondCloseTo(byName[0], user, 1.0, sourceKey))
                    return Decide(v, byName[0], MatchLevel.VeryStrong, MatchReason.SameNamePairConfirmed);
            }

            // ---- score every active employee
            var scored = _people.Where(p => p.Active)
                                .Select(p => Score(sourceKey, user, p))
                                .Where(c => c.Score > 0)
                                .OrderByDescending(c => c.Score).ThenBy(c => c.Display, StringComparer.OrdinalIgnoreCase)
                                .ToList();
            v.Candidates.AddRange(scored.Take(6));
            MatchCandidate best = scored.FirstOrDefault();
            MatchCandidate second = scored.Skip(1).FirstOrDefault();

            // The number names someone: it is certain only when the name agrees with that same person.
            long byNumber;
            Person numbered = long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out byNumber)
                ? _people.FirstOrDefault(p => p.Id == byNumber && p.Active) : null;

            if (best == null || best.Score < 0.7)
            {
                if (numbered != null && v.Candidates.All(c => c.EmployeeId != numbered.Id))
                    v.Candidates.Insert(0, new MatchCandidate { EmployeeId = numbered.Id, Display = numbered.Display, Score = 0.3, Reason = MatchReason.NumberButOtherName });
                v.Reason = best != null && best.Score >= Close ? best.Reason : MatchReason.NothingClose;
                return v;
            }

            bool nearTie = second != null && best.Score - second.Score < Gap;
            if (nearTie)
            {
                v.Reason = MatchReason.NearTie;
                return v;
            }

            if (numbered != null && numbered.Id != best.EmployeeId)
            {
                // The number points to one person and the name to another: ask.
                if (v.Candidates.All(c => c.EmployeeId != numbered.Id))
                    v.Candidates.Insert(1, new MatchCandidate { EmployeeId = numbered.Id, Display = numbered.Display, Score = 0.3, Reason = MatchReason.NumberButOtherName });
                v.Reason = MatchReason.NumberButOtherName;
                return v;
            }

            if (numbered != null && numbered.Id == best.EmployeeId)
                return Decide(v, best.EmployeeId, MatchLevel.Certain, MatchReason.SameNumberAndName);

            if (best.Score >= 0.93)
                return Decide(v, best.EmployeeId, MatchLevel.VeryStrong, best.Reason);

            // Level 3 only when exactly ONE candidate is close.
            if (second != null && second.Score >= Close)
            {
                v.Reason = MatchReason.NearTie;
                return v;
            }
            return Decide(v, best.EmployeeId, MatchLevel.Likely, best.Reason);
        }

        private MatchVerdict Decide(MatchVerdict v, long employeeId, MatchLevel level, MatchReason reason)
        {
            v.EmployeeId = employeeId;
            v.Level = level;
            v.Reason = reason;
            if (v.Candidates.All(c => c.EmployeeId != employeeId))
            {
                Person p = _people.First(x => x.Id == employeeId);
                v.Candidates.Insert(0, new MatchCandidate { EmployeeId = employeeId, Display = p.Display, Score = 1, Reason = reason });
            }
            return v;
        }

        private bool SecondCloseTo(long chosen, ClockUser user, double chosenScore, string sourceKey)
        {
            return _people.Where(p => p.Active && p.Id != chosen).Select(p => Score(sourceKey, user, p)).Any(c => c.Score > chosenScore - Gap);
        }

        // ------------------------------------------------------------------ scoring one pair

        public MatchCandidate Score(string sourceKey, ClockUser user, Person p)
        {
            var c = new MatchCandidate { EmployeeId = p.Id, Display = p.Display };
            Forms f = _forms.TryGetValue(p.Id, out Forms ff) ? ff : new Forms(p, _learned);
            string raw = (user.Name ?? string.Empty).Trim();
            string d = Normalize(raw);

            void Take(double s, MatchReason r) { if (s > c.Score) { c.Score = s; c.Reason = r; } }

            // A name typed in Arabic on the device: compare with the Arabic record, then with the Latin one.
            if (HasArabic(raw))
            {
                string at = ArabicText(raw), ask = ArabicSkeleton(raw);
                if (at.Length >= 2 && (at == f.ArabicTextLF || at == f.ArabicTextFL)) Take(1.0, at == f.ArabicTextLF ? MatchReason.ExactName : MatchReason.ExactNameReversed);
                if (ask.Length >= 3 && (ask == f.ArabicLF || ask == f.ArabicFL || ask == f.ArabicLF2 || ask == f.ArabicFL2)) Take(0.8, MatchReason.SpellingVariant);
                if (ask.Length >= 3 && (ask == f.SkelLF || ask == f.SkelFL)) Take(0.8, MatchReason.ArabicReadsTheSame);
                string[] at2 = Tokens(raw).Select(ArabicSkeleton).Where(x => x.Length >= 3).ToArray();
                if (c.Score < 0.4 && at2.Any(x => (f.LastArabic.Length >= 3 && x == f.LastArabic) || (f.LastSkel.Length >= 3 && x == f.LastSkel))) Take(0.4, MatchReason.NothingClose);
                return c;
            }
            if (d.Length < 2) return c;

            // Exact, either order.
            if (f.LatinLF.Length > 0 && d == f.LatinLF) Take(1.0, MatchReason.ExactName);
            if (f.LatinFL.Length > 0 && d == f.LatinFL) Take(1.0, MatchReason.ExactNameReversed);

            // Exact through a spelling the user confirmed.
            string dc = Canonical(raw);
            if (_learned.Pairs.Count > 0 && (dc == f.CanonLF || dc == f.CanonFL) && f.CanonLF.Length > 0) Take(0.97, MatchReason.SpellingLearned);

            // Truncation: the device name is the beginning of the employee's name.
            foreach (string form in new[] { f.LatinLF, f.LatinFL })
            {
                if (form.Length == 0 || d.Length >= form.Length || d.Length < 6 || !form.StartsWith(d, StringComparison.Ordinal)) continue;
                int cut;
                bool learnedCut = sourceKey != null && _learned.CutLength.TryGetValue(sourceKey, out cut) && cut == raw.Length;
                // The part before the cut must contain the WHOLE first word (a cut in the surname itself is weak).
                string firstWord = form == f.LatinLF ? f.LastNorm : f.FirstNorm;
                bool wholeFirstWord = firstWord.Length > 0 && d.Length > firstWord.Length && d.StartsWith(firstWord, StringComparison.Ordinal);
                double coverage = (double)d.Length / form.Length;
                if (learnedCut && wholeFirstWord) Take(0.93, MatchReason.TruncatedLearned);
                else Take(wholeFirstWord ? 0.82 + 0.08 * coverage : 0.62, MatchReason.Truncated);
            }

            // Another spelling that reads the same (Mohamed / Mohammed / Mohammad / M'hamed).
            string ds = Skeleton(raw);
            if (ds.Length >= 3)
            {
                if (ds == f.SkelLF || ds == f.SkelFL) Take(0.8, MatchReason.SpellingVariant);
                // Arabic record: transliterated, it reads the same as the device's Latin.
                if (f.ArabicLF.Length > 0 && (ds == f.ArabicLF || ds == f.ArabicFL || ds == f.ArabicLF2 || ds == f.ArabicFL2)) Take(0.8, MatchReason.ArabicReadsTheSame);
                // A cut Latin name against an employee recorded ONLY in Arabic (Latin records use the truncation rule).
                if (f.LatinLF.Length == 0 && f.ArabicLF.Length > 0 && ds.Length >= 4 && (f.ArabicLF.StartsWith(ds, StringComparison.Ordinal) || f.ArabicFL.StartsWith(ds, StringComparison.Ordinal))
                    && ds.Length < Math.Max(f.ArabicLF.Length, f.ArabicFL.Length))
                    Take(0.72, MatchReason.ArabicReadsTheSame);
            }

            // Weak hints, only to LIST candidates for the user (never enough to decide).
            string[] tokens = Tokens(raw).Select(Normalize).Where(t => t.Length > 1).ToArray();
            if (tokens.Any(t => t == f.LastNorm || Skeleton(t) == f.LastSkel && f.LastSkel.Length >= 3 || (f.LastArabic.Length >= 3 && Skeleton(t) == f.LastArabic))) Take(0.4, MatchReason.NothingClose);
            else if (tokens.Any(t => t.Length >= 3 && (t == f.FirstNorm))) Take(0.25, MatchReason.NothingClose);
            return c;
        }

        /// <summary>The employee's name in every form we compare.</summary>
        private sealed class Forms
        {
            public readonly string LatinLF, LatinFL, CanonLF, CanonFL, SkelLF, SkelFL, ArabicLF, ArabicFL, LastNorm, FirstNorm, LastSkel, LastArabic, ArabicTextLF, ArabicTextFL, ArabicLF2, ArabicFL2;

            public Forms(Person p, Learned learned)
            {
                string last = p.LastFr ?? string.Empty, first = p.FirstFr ?? string.Empty;
                LastNorm = Normalize(last);
                FirstNorm = Normalize(first);
                // Normalised as ONE string, exactly like the device's name (a doubled letter across the space —
                // « BRAHIMI IMANE » — is merged on both sides, so an exact name stays exact).
                LatinLF = LastNorm.Length > 0 || FirstNorm.Length > 0 ? Normalize(last + " " + first) : string.Empty;
                LatinFL = LatinLF.Length > 0 ? Normalize(first + " " + last) : string.Empty;
                var m = new NameMatcher(new Person[0], null, learned);
                CanonLF = LatinLF.Length > 0 ? m.Canonical(last + " " + first) : string.Empty;
                CanonFL = LatinLF.Length > 0 ? m.Canonical(first + " " + last) : string.Empty;
                SkelLF = LatinLF.Length > 0 ? Skeleton(last + " " + first) : string.Empty;
                SkelFL = LatinLF.Length > 0 ? Skeleton(first + " " + last) : string.Empty;
                LastSkel = Skeleton(last);
                string la = p.LastAr ?? string.Empty, fa = p.FirstAr ?? string.Empty;
                LastArabic = ArabicSkeleton(la);
                ArabicLF = la.Length + fa.Length > 0 ? ArabicSkeleton(la) + ArabicSkeleton(fa) : string.Empty;
                ArabicFL = ArabicLF.Length > 0 ? ArabicSkeleton(fa) + ArabicSkeleton(la) : string.Empty;
                ArabicLF2 = la.Length + fa.Length > 0 ? ArabicSkeleton(la + " " + fa, true) : string.Empty;
                ArabicFL2 = ArabicLF2.Length > 0 ? ArabicSkeleton(fa + " " + la, true) : string.Empty;
                ArabicTextLF = la.Length + fa.Length > 0 ? ArabicText(la) + ArabicText(fa) : string.Empty;
                ArabicTextFL = ArabicTextLF.Length > 0 ? ArabicText(fa) + ArabicText(la) : string.Empty;
            }
        }

        // ------------------------------------------------------------------ normalisation (public: tests use it)

        /// <summary>Upper case, no accents, no apostrophes / hyphens / spaces / digits, doubled letters collapsed.</summary>
        public static string Normalize(string s)
        {
            var b = new StringBuilder();
            foreach (char ch in (s ?? string.Empty).Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                char u = char.ToUpperInvariant(ch);
                if (u >= 'A' && u <= 'Z')
                {
                    if (b.Length > 0 && b[b.Length - 1] == u) continue;
                    b.Append(u);
                }
            }
            return b.ToString();
        }

        /// <summary>The words of a name (spaces, dots, commas, hyphens and apostrophes split nothing else).</summary>
        public static IEnumerable<string> Tokens(string s) =>
            (s ?? string.Empty).Split(new[] { ' ', '.', ',', ';', '\t', '/' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The name with every learned spelling pair applied, word by word, then normalised.</summary>
        public string Canonical(string s)
        {
            var sb = new StringBuilder();
            foreach (string t in Tokens(s))
            {
                string n = Normalize(t);
                foreach (string[] pair in _learned.Pairs)
                {
                    if (pair.Length == 2 && n == pair[0]) { n = pair[1]; break; }
                }
                sb.Append(n);
            }
            return sb.ToString();
        }

        /// <summary>
        /// The consonant skeleton of a Latin name, with the usual Algerian transliteration folds:
        /// DJ→J, TCH/SH→CH, KH/Q/G→K, GH→K, W dropped, TH→T, DH→D, PH→F, C→S (not in CH); vowels and Y removed.
        /// « MOHAMED », « MOHAMMED », « MOHAMMAD », « M'HAMED » all give MHMD.
        /// </summary>
        public static string Skeleton(string s)
        {
            string n = string.Concat(Tokens(s).Select(Normalize));
            n = n.Replace("TCH", "\u0001").Replace("SH", "\u0001").Replace("CH", "\u0001")
                 .Replace("DJ", "J").Replace("KH", "K").Replace("GH", "G").Replace("TH", "T").Replace("DH", "D").Replace("PH", "F")
                 .Replace("Q", "K").Replace("G", "K").Replace("C", "S").Replace("W", "").Replace("\u0001", "\u0002");
            var b = new StringBuilder();
            foreach (char ch in n)
            {
                if ("AEIOUY".IndexOf(ch) >= 0) continue;
                if (ch == '\u0002') { b.Append("CH"); continue; }
                b.Append(ch);
            }
            return b.ToString();
        }

        /// <summary>The same skeleton, from an Arabic name (long vowels, alef, ع, ة and diacritics dropped).</summary>
        public static string ArabicSkeleton(string s) => ArabicSkeleton(s, false);

        /// <summary>
        /// <paramref name="dropArticle"/>: « ال » at the start of a word after the first is not pronounced in the
        /// Latin spelling people use (« فاطمة الزهراء » → « Fatma Zohra »), while « عبد القادر » keeps it
        /// (« Abdelkader »). Both forms are compared.
        /// </summary>
        public static string ArabicSkeleton(string s, bool dropArticle)
        {
            var b = new StringBuilder();
            string text = s ?? string.Empty;
            if (dropArticle)
            {
                string[] words = text.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 1; i < words.Length; i++)
                    if (words[i].StartsWith("ال", StringComparison.Ordinal) && words[i].Length > 3) words[i] = words[i].Substring(2);
                text = string.Join(" ", words);
            }
            char prev = '\0';
            foreach (char ch in text)
            {
                if (ch == ' ' || ch == '-' || ch == 'ـ') continue;
                if (ch >= 'ً' && ch <= 'ْ') continue; // harakat, shadda, sukun
                if (ch == prev) continue;                         // doubled letter written twice
                prev = ch;
                string latin;
                switch (ch)
                {
                    case 'ب': latin = "B"; break;
                    case 'ت': case 'ط': case 'ث': latin = "T"; break;
                    case 'ج': latin = "J"; break;
                    case 'ح': case 'ه': latin = "H"; break;
                    case 'خ': case 'ق': case 'ك': latin = "K"; break;
                    case 'د': case 'ذ': case 'ض': case 'ظ': latin = "D"; break;
                    case 'ر': latin = "R"; break;
                    case 'ز': latin = "Z"; break;
                    case 'س': case 'ص': latin = "S"; break;
                    case 'ش': latin = "CH"; break;
                    case 'غ': latin = "K"; break;
                    case 'ف': latin = "F"; break;
                    case 'ل': latin = "L"; break;
                    case 'م': latin = "M"; break;
                    case 'ن': latin = "N"; break;
                    case 'و': latin = ""; break;
                    default: latin = ""; break; // ا أ إ آ ء ئ ؤ ى ي ع ة and anything else
                }
                b.Append(latin);
            }
            return b.ToString();
        }

        public static bool HasArabic(string s) => (s ?? string.Empty).Any(ch => ch >= '؀' && ch <= 'ۿ');

        /// <summary>Arabic letters only, with the usual spelling variants unified (أ إ آ → ا, ة → ه, ى → ي), no harakat, no spaces.</summary>
        public static string ArabicText(string s)
        {
            var b = new StringBuilder();
            foreach (char ch in s ?? string.Empty)
            {
                if (ch < 'ء' || ch > 'ي' || ch == 'ـ') continue; // letters only (no harakat, tatweel, spaces, Latin)
                b.Append(ch == 'أ' || ch == 'إ' || ch == 'آ' ? 'ا' : ch == 'ة' ? 'ه' : ch == 'ى' ? 'ي' : ch);
            }
            return b.ToString();
        }

        private static bool SameText(string a, string b) =>
            string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

        // ------------------------------------------------------------------ learning

        /// <summary>
        /// The user confirmed (or chose) <paramref name="employee"/> for <paramref name="user"/>: learn the PATTERN
        /// so the same kind of case is not asked again (cut length of this device; spelling pairs).
        /// </summary>
        public static void Learn(Learned learned, string sourceKey, ClockUser user, Person employee)
        {
            if (learned == null || user == null || employee == null) return;
            string raw = (user.Name ?? string.Empty).Trim();
            string d = Normalize(raw);
            string lf = Normalize(employee.LastFr) + Normalize(employee.FirstFr);
            string fl = Normalize(employee.FirstFr) + Normalize(employee.LastFr);
            if (d.Length >= 6 && d.Length < Math.Max(lf.Length, fl.Length) && (lf.StartsWith(d, StringComparison.Ordinal) || fl.StartsWith(d, StringComparison.Ordinal)) && sourceKey != null)
            {
                learned.CutLength[sourceKey] = raw.Length;
                return;
            }
            // Spelling pairs: word against word, in the order that lines up.
            string[] dt = Tokens(raw).Select(Normalize).Where(x => x.Length > 0).ToArray();
            string[] et = Tokens((employee.LastFr ?? "") + " " + (employee.FirstFr ?? "")).Select(Normalize).Where(x => x.Length > 0).ToArray();
            if (dt.Length != et.Length || dt.Length == 0) return;
            string[] etRev = et.Reverse().ToArray();
            string[] target = dt.Zip(et, (a, b) => Skeleton(a) == Skeleton(b)).All(x => x) ? et
                            : dt.Zip(etRev, (a, b) => Skeleton(a) == Skeleton(b)).All(x => x) ? etRev : null;
            if (target == null) return;
            for (int i = 0; i < dt.Length; i++)
            {
                if (dt[i] != target[i] && !learned.Pairs.Any(p => p.Length == 2 && p[0] == dt[i]))
                    learned.Pairs.Add(new[] { dt[i], target[i] });
            }
        }

        /// <summary>The reason, in plain words, in the user's language (« fr » or « ar »).</summary>
        public static string Explain(MatchReason reason, string lang)
        {
            bool ar = lang == "ar";
            switch (reason)
            {
                case MatchReason.AlreadyLinked: return ar ? "ربط أكدته من قبل" : "lien que vous avez déjà confirmé";
                case MatchReason.AlreadyLinkedOtherDevice: return ar ? "نفس الشخص مربوط في جهاز آخر (نفس الرقم ونفس الاسم)" : "même personne déjà liée sur un autre appareil (même numéro, même nom)";
                case MatchReason.SameCard: return ar ? "نفس البطاقة" : "même badge";
                case MatchReason.SameNumberAndName: return ar ? "نفس الرقم ونفس الاسم" : "même numéro et même nom";
                case MatchReason.SameNamePairConfirmed: return ar ? "نفس الاسم الذي أكدته من قبل" : "même nom que celui que vous avez confirmé";
                case MatchReason.ExactName: return ar ? "الاسم نفسه تماما" : "le nom est identique";
                case MatchReason.ExactNameReversed: return ar ? "الاسم نفسه، بترتيب معكوس" : "le même nom, dans l'ordre inverse";
                case MatchReason.Truncated: return ar ? "الاسم مقطوع في الجهاز" : "le nom est tronqué sur l'appareil";
                case MatchReason.TruncatedLearned: return ar ? "نفس طريقة القطع التي أكدتها" : "même coupure que celle que vous avez confirmée";
                case MatchReason.ArabicReadsTheSame: return ar ? "الاسم العربي يقرأ نفس الشيء بالحروف اللاتينية" : "le nom arabe se lit de la même façon en lettres latines";
                case MatchReason.SpellingVariant: return ar ? "نفس الاسم بكتابة مختلفة" : "le même nom, écrit autrement";
                case MatchReason.SpellingLearned: return ar ? "كتابة أكدتها من قبل" : "orthographe que vous avez déjà confirmée";
                case MatchReason.NearTie: return ar ? "عدة موظفين قريبين بنفس الدرجة" : "plusieurs employés sont aussi proches";
                case MatchReason.RejectedByUser: return ar ? "قلت إنه ليس هذا الشخص: اختر بنفسك" : "vous avez dit que ce n'était pas lui : choisissez";
                case MatchReason.NameChangedOnDevice: return ar ? "تغيّر الاسم في الجهاز لهذا الرقم منذ الربط" : "le nom sur l'appareil a changé pour ce numéro depuis le lien";
                case MatchReason.NumberButOtherName: return ar ? "الرقم يدل على موظف والاسم على موظف آخر" : "le numéro désigne un employé et le nom un autre";
                case MatchReason.Ignored: return ar ? "متجاهل دائما" : "ignoré pour toujours";
                default: return ar ? "لا يوجد اسم قريب" : "aucun nom proche";
            }
        }

        /// <summary>The sentence printed under every level-4 item.</summary>
        public static string RefusalSentence(string lang) => lang == "ar"
            ? "لم نربط هذا الشخص تلقائيا، لأن الخطأ هنا يرسل حضور عامل إلى كشف راتب عامل آخر."
            : "Nous n'avons pas rapproché celui-ci automatiquement, car une erreur ici enverrait le pointage d'un salarié sur la fiche de paie d'un autre salarié.";
    }
}
