using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Data.Sync
{
    /// <summary>
    /// 1.68.0: which saves two different versions of the program can exchange. A version difference never freezes a
    /// company and never loses anything:
    ///  - an OLDER save (schema 55 or more) is always taken: every migration of this program only adds tables and columns
    ///    (never removes or renames one), so everything an older program names exists in a newer one;
    ///  - a NEWER save is taken when every table and column it names exists here; otherwise it WAITS, kept, with a
    ///    sentence naming the version to install, and is taken by itself after the update;
    ///  - below schema 55 there is no change log: those programs do not exchange this way at all.
    /// </summary>
    public static class SyncVersions
    {
        /// <summary>The first schema with the change log (1.68.0).</summary>
        public const int OldestReadable = 55;

        /// <summary>Schema → the first program version that has it (for the sentence « installez la version … »).</summary>
        private static readonly Dictionary<int, string> Programs = new Dictionary<int, string> { [55] = "1.68.0", [56] = "1.68.0" };

        public static string ProgramFor(int schema) => Programs.TryGetValue(schema, out string v) ? v : null;

        /// <summary>This program's version (« 1.68.0 »), carried by every save and office entry so that an older PC can
        /// name the version to install (it cannot know a newer version's number by itself).</summary>
        public static readonly string ThisProgram = Read();

        private static string Read()
        {
            var a = typeof(SyncVersions).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
            string v = a.Length > 0 ? ((System.Reflection.AssemblyInformationalVersionAttribute)a[0]).InformationalVersion : null;
            if (string.IsNullOrEmpty(v)) v = typeof(SyncVersions).Assembly.GetName().Version.ToString(3);
            int plus = v.IndexOf('+');
            return plus > 0 ? v.Substring(0, plus) : v;
        }

        /// <summary>The version to install, from a reason or state « …:schema:program ».</summary>
        public static string Needed(int schema, string program) => !string.IsNullOrEmpty(program) ? program : ProgramFor(schema);

        public static bool CanApply(SQLiteConnection c, int sender, int receiver, IEnumerable<RowOp> ops)
        {
            if (sender < OldestReadable) return false;
            if (sender <= receiver) return true;
            return Fits(c, ops);
        }

        private static readonly Regex Name = new Regex("^[A-Za-z_][A-Za-z0-9_]*$");

        /// <summary>True when every table and column these changes name exists in this database.</summary>
        public static bool Fits(SQLiteConnection c, IEnumerable<RowOp> ops)
        {
            var known = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (RowOp op in ops ?? Enumerable.Empty<RowOp>())
            {
                if (op?.Table == null || !Name.IsMatch(op.Table)) return false;
                if (!known.TryGetValue(op.Table, out HashSet<string> cols)) known[op.Table] = cols = Columns(c, op.Table);
                if (cols.Count == 0) return false;
                foreach (JObject part in new[] { op.Key, op.Fields, op.Base })
                    if (part != null && part.Properties().Any(p => !cols.Contains(p.Name))) return false;
            }
            return true;
        }

        private static HashSet<string> Columns(SQLiteConnection c, string table)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA table_info(\"" + table + "\")";
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) set.Add(r.GetString(1));
            }
            return set;
        }
    }
}
