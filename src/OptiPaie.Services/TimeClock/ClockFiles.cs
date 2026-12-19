using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.57.0 — the file route, which is what makes « any device » true: every attendance device can export a file.
    ///   * ZKTeco USB logs are read with NO mapping: « 1_attlog.dat », « &lt;serial&gt;_attlog.dat/.txt » (user number,
    ///     date-time, status columns; tab-separated, no header) and the older « AGL_001.TXT / GLOG.TXT »
    ///     (header « No Mchn EnNo Name Mode IOMd DateTime »).
    ///   * ANY other CSV / Excel / text log goes through the mapping step (the same idea as the employee import):
    ///     usual column names are recognised, the user confirms, the mapping is remembered.
    /// A file that is not fully understood imports NOTHING and says exactly what was not understood.
    /// </summary>
    public static class ClockFiles
    {
        public enum Kind { Unknown, ZkAttlog, ZkGlog, Table }

        /// <summary>The fields a punch file can carry; the mapping step links them to the file's columns.</summary>
        public static class Field
        {
            public const string User = "User";
            public const string Name = "Name";
            public const string DateTime = "DateTime";
            public const string Date = "Date";
            public const string Time = "Time";
            public static readonly string[] All = { User, Name, DateTime, Date, Time };
        }

        private static readonly Dictionary<string, string[]> Usual = new Dictionary<string, string[]>
        {
            { Field.User, new[] { "enno", "acno", "userid", "id", "no", "numero", "num", "matricule", "badge", "code", "personid", "employeeid", "empid", "idutilisateur", "nopersonnel", "رقم", "المعرف" } },
            { Field.Name, new[] { "name", "nom", "nomprenom", "employe", "employee", "username", "utilisateur", "الاسم" } },
            { Field.DateTime, new[] { "datetime", "dateheure", "checktime", "punchtime", "horodatage", "pointage", "timestamp", "dateettime", "time&date", "timedate", "التاريخوالوقت" } },
            { Field.Date, new[] { "date", "jour", "day", "التاريخ" } },
            { Field.Time, new[] { "time", "heure", "hour", "الوقت" } },
        };

        public sealed class Result
        {
            public Kind Kind { get; set; }
            public ClockReading Reading { get; } = new ClockReading();
            /// <summary>Set when the file is a table we can read once its columns are mapped.</summary>
            public ImportTable Table { get; set; }
            public Dictionary<string, int> Mapping { get; } = new Dictionary<string, int>();
            public bool NeedsMapping { get; set; }
            /// <summary>Everything that was not understood, in plain words. When not empty, NOTHING is imported.</summary>
            public List<string> NotUnderstood { get; } = new List<string>();
            public string DateOrder { get; set; }
        }

        private static readonly Regex AttlogLine = new Regex(@"^\s*(?<u>[^\t ]+)[\t ]+(?<d>\d{4}-\d{1,2}-\d{1,2})[\t ]+(?<t>\d{1,2}:\d{2}(:\d{2})?)(?<rest>.*)$", RegexOptions.Compiled);

        /// <summary>Reads a file. <paramref name="readTable"/> reads CSV / Excel into a table (the employee-import reader).</summary>
        public static Result Read(string path, Func<string, ImportTable> readTable, IReadOnlyDictionary<string, string> rememberedMapping = null)
        {
            var res = new Result();
            res.Reading.Info.Reach = ClockReach.Ok;
            string name = Path.GetFileName(path) ?? string.Empty;
            string ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception)
            {
                res.NotUnderstood.Add("Le fichier ne peut pas être ouvert. / لا يمكن فتح الملف.");
                return res;
            }

            // Excel goes through the employee-import reader; CSV and text are read below (any separator: ; , tab).
            if (ext == ".xlsx" || ext == ".xls")
            {
                return FromTable(res, name, SafeTable(path, readTable, res), rememberedMapping);
            }

            if (LooksBinary(bytes))
            {
                res.NotUnderstood.Add("Ce fichier est chiffré par l'appareil (option « chiffrer » à l'export). Refaites l'export avec cette option désactivée. / هذا الملف مشفّر من الجهاز (خيار التشفير عند التصدير). أعد التصدير بعد إلغاء هذا الخيار.");
                return res;
            }

            string text = Decode(bytes);
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Where(l => l.Trim().Length > 0).ToArray();
            if (lines.Length == 0)
            {
                res.NotUnderstood.Add("Le fichier est vide. / الملف فارغ.");
                return res;
            }

            // 1. ZKTeco attlog: every line « user  yyyy-MM-dd HH:mm:ss  … », no header.
            int attlogLines = lines.Count(l => AttlogLine.IsMatch(l));
            if (attlogLines == lines.Length || (attlogLines >= lines.Length - 1 && attlogLines > 0 && !AttlogLine.IsMatch(lines[0])))
            {
                res.Kind = Kind.ZkAttlog;
                int n = 0;
                foreach (string l in lines)
                {
                    n++;
                    Match m = AttlogLine.Match(l);
                    if (!m.Success) { if (n == 1) continue; Fail(res, n, l); continue; }
                    DateTime t;
                    if (!DateTime.TryParseExact(m.Groups["d"].Value + " " + Pad(m.Groups["t"].Value), "yyyy-M-d HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                    { Fail(res, n, l); continue; }
                    string[] rest = m.Groups["rest"].Value.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int state = 0;
                    if (rest.Length >= 2) int.TryParse(rest[1], out state);
                    res.Reading.Punches.Add(new ClockPunch { UserNumber = m.Groups["u"].Value.Trim(), Time = t, State = state });
                }
                res.Reading.SourceKey = SerialFrom(name, "file:" + Path.GetFileNameWithoutExtension(name));
                return Finish(res);
            }

            // 2. Older ZKTeco « GLOG / AGL » with its header line.
            string[] head = Split(lines[0]);
            int iEn = IndexOf(head, "enno"), iDt = IndexOf(head, "datetime"), iName = IndexOf(head, "name");
            if (iEn >= 0 && iDt >= 0)
            {
                res.Kind = Kind.ZkGlog;
                var users = new Dictionary<string, string>();
                var rows = new List<IReadOnlyList<string>>();
                for (int n = 1; n < lines.Length; n++)
                {
                    string[] f = Split(lines[n]);
                    // The date and the time may be two fields when the separator is a space.
                    if (f.Length <= iDt) { Fail(res, n + 1, lines[n]); continue; }
                    string dt = f.Length > iDt + 1 && Regex.IsMatch(f[iDt + 1], @"^\d{1,2}:\d{2}") ? f[iDt] + " " + f[iDt + 1] : f[iDt];
                    rows.Add(new[] { f[iEn], iName >= 0 && f.Length > iName ? f[iName] : string.Empty, dt });
                }
                var table = new ImportTable(new[] { "EnNo", "Name", "DateTime" }, rows);
                res.Mapping[Field.User] = 0;
                res.Mapping[Field.Name] = 1;
                res.Mapping[Field.DateTime] = 2;
                Parse(res, table);
                res.Reading.SourceKey = SerialFrom(name, "file:" + Path.GetFileNameWithoutExtension(name));
                return Finish(res);
            }

            // 3. Any other text log: a table with a header, separated by tab, semicolon or comma.
            char sep = new[] { '\t', ';', ',' }.OrderByDescending(c => lines[0].Count(x => x == c)).First();
            var trows = lines.Skip(1).Select(l => (IReadOnlyList<string>)l.Split(sep).Select(s => s.Trim().Trim('"')).ToList()).ToList();
            var ttable = new ImportTable(lines[0].Split(sep).Select(s => s.Trim().Trim('"')).ToList(), trows);
            return FromTable(res, name, ttable, rememberedMapping);
        }

        private static ImportTable SafeTable(string path, Func<string, ImportTable> readTable, Result res)
        {
            try { return readTable?.Invoke(path); }
            catch (Exception)
            {
                res.NotUnderstood.Add("Le tableau ne peut pas être lu (fichier ouvert ailleurs ou abîmé). / لا يمكن قراءة الجدول (الملف مفتوح في برنامج آخر أو تالف).");
                return null;
            }
        }

        private static Result FromTable(Result res, string name, ImportTable table, IReadOnlyDictionary<string, string> remembered)
        {
            if (table == null || table.Headers.Count == 0)
            {
                if (res.NotUnderstood.Count == 0) res.NotUnderstood.Add("Aucune colonne trouvée dans le fichier. / لم نجد أي عمود في الملف.");
                return res;
            }
            res.Kind = Kind.Table;
            res.Table = table;
            foreach (string field in Field.All)
            {
                int idx = -1;
                if (remembered != null && remembered.TryGetValue(field, out string header) && !string.IsNullOrEmpty(header))
                    idx = table.Headers.ToList().FindIndex(h => Loose(h) == Loose(header));
                if (idx < 0) idx = Find(field, table.Headers);
                if (idx >= 0) res.Mapping[field] = idx;
            }
            // Not sure enough: the user confirms the columns first (nothing is read before).
            res.NeedsMapping = true;
            res.Reading.SourceKey = "file:" + Path.GetFileNameWithoutExtension(name);
            return res;
        }

        /// <summary>Applies a (confirmed) mapping to a table: punches, plus device users when a name column exists.</summary>
        public static Result ApplyMapping(Result res, IReadOnlyDictionary<string, int> mapping)
        {
            var chosen = (mapping ?? new Dictionary<string, int>()).ToList(); // may be res.Mapping itself
            res.Mapping.Clear();
            foreach (var kv in chosen) if (kv.Value >= 0) res.Mapping[kv.Key] = kv.Value;
            res.NotUnderstood.Clear();
            res.Reading.Punches.Clear();
            res.Reading.Users.Clear();
            if (!res.Mapping.ContainsKey(Field.User))
                res.NotUnderstood.Add("Choisissez la colonne du numéro de la personne. / اختر عمود رقم الشخص.");
            if (!res.Mapping.ContainsKey(Field.DateTime) && !(res.Mapping.ContainsKey(Field.Date) && res.Mapping.ContainsKey(Field.Time)))
                res.NotUnderstood.Add("Choisissez la colonne date-heure (ou la colonne date ET la colonne heure). / اختر عمود التاريخ والوقت (أو عمود التاريخ وعمود الوقت).");
            if (res.NotUnderstood.Count > 0) return res;
            Parse(res, res.Table);
            res.NeedsMapping = false;
            return Finish(res);
        }

        private static void Parse(Result res, ImportTable table)
        {
            int u = res.Mapping[Field.User];
            int nm = res.Mapping.TryGetValue(Field.Name, out int x) ? x : -1;
            var raws = new List<(int row, string user, string name, string when)>();
            int r = 1;
            foreach (IReadOnlyList<string> row in table.Rows)
            {
                r++;
                string Cell(int i) => i >= 0 && i < row.Count ? (row[i] ?? string.Empty).Trim() : string.Empty;
                string when = res.Mapping.TryGetValue(Field.DateTime, out int dt) ? Cell(dt)
                            : Cell(res.Mapping[Field.Date]) + " " + Cell(res.Mapping[Field.Time]);
                if (Cell(u).Length == 0 && when.Trim().Length == 0) continue;
                raws.Add((r, Cell(u), Cell(nm), when.Trim()));
            }

            // Day/month or month/day? Decided from the whole file, never line by line.
            bool monthFirst = false, ambiguous = false;
            foreach (var w in raws)
            {
                Match m = Regex.Match(w.when, @"^(\d{1,2})[/.\-](\d{1,2})[/.\-](\d{2,4})");
                if (!m.Success) continue;
                int b = int.Parse(m.Groups[2].Value);
                if (b > 12) monthFirst = true;
            }
            if (monthFirst && raws.Any(w => { Match m = Regex.Match(w.when, @"^(\d{1,2})[/.\-]"); return m.Success && int.Parse(m.Groups[1].Value) > 12; }))
            {
                res.NotUnderstood.Add("Les dates mélangent jour/mois et mois/jour : impossible de savoir lequel est lequel. / التواريخ تخلط بين يوم/شهر وشهر/يوم: لا يمكن معرفة الصحيح.");
                return;
            }
            if (!monthFirst && !raws.Any(w => { Match m = Regex.Match(w.when, @"^(\d{1,2})[/.\-]"); return m.Success && int.Parse(m.Groups[1].Value) > 12; }))
            {
                bool tie;
                monthFirst = AmbiguousReadsMonthFirst(raws.Select(w => w.when), out tie);
                ambiguous = tie;
            }
            res.DateOrder = monthFirst ? "MM/dd" : "dd/MM";

            var names = new Dictionary<string, string>();
            foreach (var w in raws)
            {
                if (w.user.Length == 0) { Fail(res, w.row, "(numéro vide / رقم فارغ)"); continue; }
                DateTime t;
                if (!TryWhen(w.when, monthFirst, out t)) { Fail(res, w.row, w.when); continue; }
                res.Reading.Punches.Add(new ClockPunch { UserNumber = w.user, Time = t });
                if (w.name.Length > 0 && !names.ContainsKey(w.user)) names[w.user] = w.name;
            }
            foreach (var kv in names) res.Reading.Users.Add(new ClockUser { Number = kv.Key, Name = kv.Value });
            if (ambiguous && res.Reading.Punches.Count > 0)
            {
                DateTime a = res.Reading.Punches.Min(pt => pt.Time), b = res.Reading.Punches.Max(pt => pt.Time);
                res.Reading.Notice = "Les dates de ce fichier peuvent se lire de deux façons (jour/mois ou mois/jour). Nous avons lu : du " + Long(a, "fr-FR") + " au " + Long(b, "fr-FR")
                    + ". Si ce n'est pas ça, n'enregistrez pas : exportez une période plus longue. / تواريخ هذا الملف تُقرأ بطريقتين (يوم/شهر أو شهر/يوم). قرأناها: من " + Long(a, "ar-DZ") + " إلى " + Long(b, "ar-DZ")
                    + ". إذا لم يكن هذا صحيحا فلا تحفظ: صدّر فترة أطول.";
            }
        }

        private static string Long(DateTime d, string culture)
        {
            string[] ar = { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };
            return culture.StartsWith("ar", StringComparison.Ordinal)
                ? d.Day + " " + ar[d.Month - 1] + " " + d.Year
                : d.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo(culture));
        }

        private static Result Finish(Result res)
        {
            if (res.NotUnderstood.Count > 0)
            {
                // All or nothing: a file we do not fully understand imports nothing.
                res.Reading.Punches.Clear();
                res.Reading.Users.Clear();
                res.Reading.Problem = string.Join(Environment.NewLine, res.NotUnderstood.Take(6));
                return res;
            }
            if (res.Reading.Users.Count == 0)
            {
                foreach (string n in res.Reading.Punches.Select(p => p.UserNumber).Distinct())
                    res.Reading.Users.Add(new ClockUser { Number = n, Name = string.Empty });
            }
            res.Reading.Info.PunchCount = res.Reading.Punches.Count;
            res.Reading.Info.UserCount = res.Reading.Users.Count;
            return res;
        }

        private static void Fail(Result res, int line, string content)
        {
            if (res.NotUnderstood.Count >= 6) return;
            string c = (content ?? string.Empty).Trim();
            if (c.Length > 60) c = c.Substring(0, 60) + "…";
            res.NotUnderstood.Add("Ligne " + line + " : « " + c + " » n'est pas comprise (numéro, date et heure attendus). / السطر " + line + ": « " + c + " » غير مفهوم (ننتظر الرقم والتاريخ والوقت).");
        }

        /// <summary>
        /// Every date of the file fits both day/month and month/day (all numbers up to 12: a short export, e.g. the
        /// 1st to the 12th). Audit 2026-12-09: the file was always read day-first, so a month-first export put the
        /// 1st of November on the 11th of January and the real days became absences. A device log runs day after day:
        /// the right reading is the one whose dates stay closest together; on a tie, the one nearest today.
        /// </summary>
        private static bool AmbiguousReadsMonthFirst(IEnumerable<string> whens, out bool tie)
        {
            tie = false;
            var dayFirst = new List<DateTime>();
            var monthFirst = new List<DateTime>();
            foreach (string w in whens)
            {
                if (!Regex.IsMatch(w ?? string.Empty, @"^\d{1,2}[/.\-]\d{1,2}[/.\-]\d{2,4}")) continue;
                DateTime a, b;
                if (TryWhen(w, false, out a)) dayFirst.Add(a);
                if (TryWhen(w, true, out b)) monthFirst.Add(b);
            }
            if (dayFirst.Count == 0 || monthFirst.Count == 0) return false;
            TimeSpan spanD = dayFirst.Max() - dayFirst.Min(), spanM = monthFirst.Max() - monthFirst.Min();
            if (spanM < spanD) return true;
            if (spanD < spanM) return false;
            // Every day equal to its month (05/05): both readings are the same day, nothing to warn about.
            tie = dayFirst.Max() != monthFirst.Max();
            DateTime today = DateTime.Today;
            double distD = Math.Abs((dayFirst.Max() - today).TotalDays), distM = Math.Abs((monthFirst.Max() - today).TotalDays);
            return distM < distD;
        }

        private static readonly string[] Formats =
        {
            "yyyy-M-d H:mm:ss", "yyyy-M-d H:mm", "yyyy/M/d H:mm:ss", "yyyy/M/d H:mm", "yyyy-M-dTH:mm:ss", "yyyy.M.d H:mm:ss"
        };

        private static bool TryWhen(string s, bool monthFirst, out DateTime t)
        {
            s = Regex.Replace(s ?? string.Empty, @"\s+", " ").Trim();
            if (DateTime.TryParseExact(s, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return true;
            string[] f = monthFirst
                ? new[] { "M/d/yyyy H:mm:ss", "M/d/yyyy H:mm", "M/d/yyyy h:mm:ss tt", "M/d/yyyy h:mm tt", "M-d-yyyy H:mm:ss", "M-d-yyyy H:mm", "M/d/yy H:mm" }
                : new[] { "d/M/yyyy H:mm:ss", "d/M/yyyy H:mm", "d-M-yyyy H:mm:ss", "d-M-yyyy H:mm", "d.M.yyyy H:mm:ss", "d.M.yyyy H:mm", "d/M/yy H:mm" };
            if (DateTime.TryParseExact(s, f, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return true;
            // Excel serial number (a cell read as a number).
            double serial;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out serial) && serial > 30000 && serial < 80000)
            {
                t = DateTime.FromOADate(serial);
                return true;
            }
            t = default(DateTime);
            return false;
        }

        private static string Pad(string time) => time.Count(c => c == ':') == 1 ? time + ":00" : time;

        private static string[] Split(string line)
        {
            return line.IndexOf('\t') >= 0
                ? line.Split('\t').Select(s => s.Trim()).ToArray()
                : Regex.Split(line.Trim(), @"\s{2,}|\s").Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        }

        private static int IndexOf(string[] head, string loose)
        {
            for (int i = 0; i < head.Length; i++) if (Loose(head[i]) == loose) return i;
            return -1;
        }

        public static int Find(string field, IReadOnlyList<string> headers)
        {
            var names = new List<string> { Loose(field) };
            if (Usual.TryGetValue(field, out string[] u)) names.AddRange(u);
            foreach (string n in names)
                for (int i = 0; i < headers.Count; i++)
                    if (Loose(headers[i]) == n) return i;
            return -1;
        }

        public static string Loose(string s)
        {
            var b = new StringBuilder();
            foreach (char ch in (s ?? string.Empty).Normalize(NormalizationForm.FormD))
                if (char.IsLetterOrDigit(ch) || ch == '&') b.Append(char.ToLowerInvariant(ch));
            return b.ToString();
        }

        private static string SerialFrom(string fileName, string fallback)
        {
            // « AF442045xxxxx_attlog.dat » → the serial; « 1_attlog.dat » → device number 1.
            int us = fileName.IndexOf('_');
            string prefix = us > 0 ? fileName.Substring(0, us) : string.Empty;
            // A serial number: the SAME door as the device read over the network (the links learned there apply).
            return prefix.Length > 0 ? (prefix.Length >= 6 ? "sn:" + prefix : "file:no" + prefix) : fallback;
        }

        private static bool LooksBinary(byte[] b)
        {
            int n = Math.Min(b.Length, 4096), odd = 0;
            int start = b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF)) ? 2 : 0;
            if (start == 2) return false; // UTF-16 text
            for (int i = 0; i < n; i++)
            {
                byte c = b[i];
                if (c == 9 || c == 10 || c == 13) continue;
                if (c < 32) odd++;
            }
            return n > 0 && odd > n / 20;
        }

        private static string Decode(byte[] b)
        {
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            try { return new UTF8Encoding(false, true).GetString(b); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(1252).GetString(b); }
        }
    }
}
