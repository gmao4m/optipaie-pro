using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Data.Sync
{
    /// <summary>
    /// 1.68.0: one row changed by a save. Field level: an update carries only the fields that changed (« Fields ») and
    /// what the author saw in them before (« Base »). A delete carries the whole row as it was, so it can be put back.
    /// </summary>
    public sealed class RowOp
    {
        public string Table { get; set; }
        /// <summary>insert | update | delete</summary>
        public string Op { get; set; }
        /// <summary>The primary key: column → value.</summary>
        public JObject Key { get; set; } = new JObject();
        /// <summary>insert: every column. update: the changed columns, new value. delete: every column as it was.</summary>
        public JObject Fields { get; set; } = new JObject();
        /// <summary>update: the changed columns as the author saw them before. Empty for insert and delete.</summary>
        public JObject Base { get; set; } = new JObject();

        [JsonIgnore] public string EntityId => SyncValues.KeyText(Key);

        public RowOp Clone() => new RowOp
        {
            Table = Table, Op = Op, Key = (JObject)Key.DeepClone(), Fields = (JObject)Fields.DeepClone(), Base = (JObject)Base.DeepClone()
        };
    }

    /// <summary>One save: everything a person saved in one go. It travels, and is applied, as one piece, exactly once.</summary>
    public sealed class SyncSave
    {
        public string SaveId { get; set; }
        public string DeviceId { get; set; }
        public long DeviceSeq { get; set; }
        public string Author { get; set; }
        public string Section { get; set; }
        public int Schema { get; set; }
        /// <summary>1.68.0: the sender's program version (« 1.68.0 »), for the sentence « installez la version … ».</summary>
        public string App { get; set; }
        public string CreatedUtc { get; set; }
        /// <summary>This PC's clock minus the server's, in seconds, when the save was made. Recorded, never used for order.</summary>
        public long ClockOffset { get; set; }
        /// <summary>The order number the server gave it. The only order that counts.</summary>
        public long? ServerSeq { get; set; }
        public string State { get; set; } = "pending";
        public int Attempts { get; set; }
        public string LastError { get; set; }
        /// <summary>Office only: the online user's save this one is the result of.</summary>
        public string OriginSaveId { get; set; }
        /// <summary>Office only: temporary numbers of the online user's PC → final numbers. { "Employees": { "1000000001": 31 } }</summary>
        public JObject IdMap { get; set; }
        public List<RowOp> Ops { get; set; } = new List<RowOp>();

        public string ToJson() => JsonConvert.SerializeObject(this, Formatting.None);
        public static SyncSave FromJson(string json) => JsonConvert.DeserializeObject<SyncSave>(json);
    }

    /// <summary>Values as they travel: JSON, with the SQLite storage class kept (integer, real, text, blob).</summary>
    public static class SyncValues
    {
        private const string BlobTag = "$b";

        public static JToken ToJ(SQLiteValue v)
        {
            if (v == null) return null;
            switch (v.GetTypeAffinity())
            {
                case TypeAffinity.Int64: return new JValue(v.GetInt64());
                case TypeAffinity.Double: return new JValue(v.GetDouble());
                case TypeAffinity.Null: return JValue.CreateNull();
                case TypeAffinity.Blob: return new JObject { [BlobTag] = Convert.ToBase64String(v.GetBlob()) };
                default: return new JValue(v.GetString());
            }
        }

        public static JToken ToJ(object o)
        {
            if (o == null || o is DBNull) return JValue.CreateNull();
            if (o is byte[] b) return new JObject { [BlobTag] = Convert.ToBase64String(b) };
            if (o is long || o is int || o is short || o is byte || o is bool) return new JValue(Convert.ToInt64(o, CultureInfo.InvariantCulture));
            if (o is double || o is float) return new JValue(Convert.ToDouble(o, CultureInfo.InvariantCulture));
            if (o is decimal d) return new JValue((double)d);
            return new JValue(Convert.ToString(o, CultureInfo.InvariantCulture));
        }

        /// <summary>The value to bind in a command.</summary>
        public static object ToDb(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return DBNull.Value;
            if (t is JObject o && o[BlobTag] != null) return Convert.FromBase64String((string)o[BlobTag]);
            switch (t.Type)
            {
                case JTokenType.Integer: return (long)t;
                case JTokenType.Float: return (double)t;
                case JTokenType.Boolean: return (bool)t ? 1L : 0L;
                default: return (string)t;
            }
        }

        /// <summary>Equal as stored: 3 and 3.0 are the same amount; a missing value equals null.</summary>
        public static bool Same(JToken a, JToken b)
        {
            bool na = a == null || a.Type == JTokenType.Null, nb = b == null || b.Type == JTokenType.Null;
            if (na || nb) return na && nb;
            bool numA = a.Type == JTokenType.Integer || a.Type == JTokenType.Float, numB = b.Type == JTokenType.Integer || b.Type == JTokenType.Float;
            if (numA && numB) return Math.Abs((double)a - (double)b) < 1e-9;
            if (numA || numB)
            {
                // A number kept as text on one side (« 1500.00 ») and as a number on the other.
                string s = numA ? (string)b : (string)a;
                double n = numA ? (double)a : (double)b;
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) && Math.Abs(p - n) < 1e-9;
            }
            return JToken.DeepEquals(a, b);
        }

        public static string Text(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return null;
            if (t is JObject o && o[BlobTag] != null) return "(fichier)";
            if (t.Type == JTokenType.Float) return ((double)t).ToString("0.##", CultureInfo.InvariantCulture);
            return (string)t;
        }

        public static string KeyText(JObject key) =>
            key.Count == 1 ? Convert.ToString(SyncValues.ToDb(key.Properties().First().Value), CultureInfo.InvariantCulture)
                           : string.Join(";", key.Properties().Select(p => p.Name + "=" + Convert.ToString(ToDb(p.Value), CultureInfo.InvariantCulture)));
    }

    /// <summary>What the program needs to know about one table: its columns, its key, what it points to, its natural keys.</summary>
    public sealed class TableShape
    {
        public string Name { get; private set; }
        public List<string> Columns { get; } = new List<string>();
        public List<string> KeyColumns { get; } = new List<string>();
        /// <summary>column → table it points to (the parent's key).</summary>
        public Dictionary<string, string> Links { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The UNIQUE constraints: two rows with the same values there are the same thing.</summary>
        public List<string[]> NaturalKeys { get; } = new List<string[]>();
        /// <summary>For each natural key, the condition of a partial rule (« IsDeleted = 0 »), or null.</summary>
        public List<string> NaturalWhere { get; } = new List<string>();
        public bool HasIntegerKey => KeyColumns.Count == 1 && IntegerKey;
        private bool IntegerKey;

        private static readonly ConcurrentDictionary<string, TableShape> Cache = new ConcurrentDictionary<string, TableShape>(StringComparer.OrdinalIgnoreCase);

        /// <summary>One reading per database file, table and program run (two files of different versions may differ).</summary>
        public static TableShape Of(SQLiteConnection c, string table) => Cache.GetOrAdd((c.FileName ?? string.Empty) + "|" + table, _ => Read(c, table));

        public static void Forget() => Cache.Clear();

        private static TableShape Read(SQLiteConnection c, string table)
        {
            var s = new TableShape { Name = table };
            var pk = new SortedDictionary<int, string>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA table_info(" + table + ")";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        string col = r.GetString(1);
                        s.Columns.Add(col);
                        int k = Convert.ToInt32(r.GetValue(5));
                        if (k > 0)
                        {
                            pk[k] = col;
                            if (string.Equals(Convert.ToString(r.GetValue(2)), "INTEGER", StringComparison.OrdinalIgnoreCase)) s.IntegerKey = true;
                        }
                    }
            }
            s.KeyColumns.AddRange(pk.Values);
            if (s.KeyColumns.Count != 1) s.IntegerKey = false;
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA foreign_key_list(" + table + ")";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read()) s.Links[r.GetString(3)] = r.GetString(2);
            }
            foreach (KeyValuePair<string[], string> k in NaturalOf(c, table)) { s.NaturalKeys.Add(k.Key); s.NaturalWhere.Add(k.Value); }
            return s;
        }

        private static IEnumerable<KeyValuePair<string[], string>> NaturalOf(SQLiteConnection c, string table)
        {
            var names = new List<string>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA index_list(" + table + ")";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                        if (Convert.ToInt32(r.GetValue(2)) == 1 && Convert.ToString(r.GetValue(3)) != "pk") names.Add(r.GetString(1));
            }
            foreach (string n in names)
            {
                var cols = new List<string>();
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "PRAGMA index_info(\"" + n.Replace("\"", "\"\"") + "\")";
                    using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) if (!r.IsDBNull(2)) cols.Add(r.GetString(2));
                }
                if (cols.Count == 0) continue;
                string where = null;
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT sql FROM sqlite_master WHERE type='index' AND name=@n";
                    q.Parameters.AddWithValue("@n", n);
                    string sql = q.ExecuteScalar() as string;
                    int at = sql == null ? -1 : sql.LastIndexOf(" WHERE ", StringComparison.OrdinalIgnoreCase);
                    if (at > 0) where = sql.Substring(at + 7).Trim().TrimEnd(';');
                }
                yield return new KeyValuePair<string[], string>(cols.ToArray(), where);
            }
        }
    }
}
