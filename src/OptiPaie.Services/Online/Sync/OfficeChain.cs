using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OptiPaie.Core.Enums;
using OptiPaie.Data.Context;
using OptiPaie.Data.Online;
using OptiPaie.Data.Sync;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>
    /// 1.68.0: the office's changes for the online users, role by role, as a chain: each link is « from the copy at number A
    /// to the copy at number B ». The last copy of each role is kept on disk with its number, so a link is never lost when
    /// the program closes: the next one starts where the last one ended. Every online user of a role receives the same links.
    /// </summary>
    public sealed class OfficeChain
    {
        private readonly SqliteConnectionFactory _db;
        private readonly string _dir, _file;
        private readonly Dictionary<UserRole, Link> _heads = new Dictionary<UserRole, Link>();
        private readonly Dictionary<UserRole, DateTime> _printed = new Dictionary<UserRole, DateTime>();

        private sealed class Link { public long Rev; public string Path; }

        public OfficeChain(SqliteConnectionFactory db, string dir)
        {
            _db = db; _dir = dir; _file = System.IO.Path.Combine(dir, "chain.json");
            Directory.CreateDirectory(dir);
            if (File.Exists(_file))
                foreach (JProperty p in JObject.Parse(File.ReadAllText(_file)).Properties())
                {
                    var l = p.Value.ToObject<Link>();
                    if (l != null && File.Exists(l.Path)) _heads[(UserRole)int.Parse(p.Name, CultureInfo.InvariantCulture)] = l;
                }
        }

        /// <summary>How often a link carries the fingerprint of the copy (it costs a read of the shared tables).</summary>
        public TimeSpan PrintEvery { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>This PC's program version, carried by each entry (tests set another one).</summary>
        public string Program { get; set; } = SyncVersions.ThisProgram;

        public long Rev(UserRole role) => _heads.TryGetValue(role, out Link l) ? l.Rev : 0;

        /// <summary>Rows missing from a copy that nobody deleted: never passed on as deletes (counted for the proofs).</summary>
        public int Kept { get; private set; }

        public bool Has(UserRole role) => _heads.ContainsKey(role);

        /// <summary>
        /// The next link for a role, at number <paramref name="rev"/>: null when this role's copy did not change. The first
        /// call for a role only starts the chain (an online user of it gets a whole copy first).
        /// </summary>
        public JObject Next(UserRole role, long rev)
        {
            string path = System.IO.Path.Combine(_dir, "chain-" + (int)role + "-" + rev.ToString(CultureInfo.InvariantCulture) + ".db");
            if (File.Exists(path)) File.Delete(path);
            ReplicaCopy.Create(_db, path, role, false);
            if (!_heads.TryGetValue(role, out Link head))
            {
                Set(role, new Link { Rev = rev, Path = path });
                return null;
            }
            if (rev <= head.Rev) { File.Delete(path); return null; }
            ReplicaCopy.Align(head.Path, path); // after an update of the program: the previous copy gets the new columns first
            byte[] delta = ReplicaCopy.Difference(head.Path, path);
            if (delta == null) { File.Delete(path); return null; } // nothing changed for this role: the chain stays where it is
            List<RowOp> ops = new List<RowOp>();
            var consumed = new List<long>();
            using (var copy = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
                using (SQLiteConnection office = _db.CreateOpenConnection())
                {
                    copy.Open();
                    foreach (RowOp op in ChangeLog.Ops(copy, delta))
                    {
                        if (op.Op == "delete")
                        {
                            // Only a delete a person made travels. A row missing for another reason is never deleted elsewhere.
                            long noted = SyncDeletes.Find(office, op.Table, op.EntityId);
                            if (noted == 0) { Kept++; continue; }
                            consumed.Add(noted);
                        }
                        ops.Add(op);
                    }
                    if (consumed.Count > 0) SyncDeletes.Forget(office, consumed);
                }
            if (ops.Count == 0)
            {
                // The copy moves on (what was skipped stays skipped), but nothing travels.
                string was = head.Path;
                Set(role, new Link { Rev = rev, Path = path });
                try { File.Delete(was); } catch (IOException) { }
                return new JObject { ["k"] = "office", ["from"] = head.Rev, ["to"] = rev, ["role"] = (int)role, ["ops"] = new JArray() };
            }
            var link = new JObject
            {
                ["k"] = "office", ["from"] = head.Rev, ["to"] = rev, ["role"] = (int)role,
                ["ops"] = JArray.FromObject(ops), ["app"] = Program
            };
            if (!_printed.TryGetValue(role, out DateTime at) || DateTime.UtcNow - at >= PrintEvery)
            {
                using (var c = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
                {
                    c.Open();
                    link["fp"] = SyncFingerprint.Text(SyncFingerprint.Of(c));
                }
                _printed[role] = DateTime.UtcNow;
            }
            string old = head.Path;
            Set(role, new Link { Rev = rev, Path = path });
            try { File.Delete(old); } catch (IOException) { }
            return link;
        }

        /// <summary>The copy of a role at its last link (a whole copy is made from the same point of the chain).</summary>
        public string HeadPath(UserRole role) => _heads.TryGetValue(role, out Link l) ? l.Path : null;

        /// <summary>The office's fingerprint of a role's copy now (« Réparer »).</summary>
        public string Print(UserRole role)
        {
            string p = HeadPath(role);
            if (p == null) return null;
            using (var c = new SQLiteConnection("Data Source=" + p + ";Version=3;Pooling=False;Read Only=True;"))
            {
                c.Open();
                return SyncFingerprint.Text(SyncFingerprint.Of(c));
            }
        }

        private void Set(UserRole role, Link l)
        {
            _heads[role] = l;
            var o = new JObject();
            foreach (KeyValuePair<UserRole, Link> h in _heads) o[((int)h.Key).ToString(CultureInfo.InvariantCulture)] = JObject.FromObject(h.Value);
            string tmp = _file + ".tmp";
            File.WriteAllText(tmp, o.ToString(Formatting.None));
            if (File.Exists(_file)) File.Delete(_file);
            File.Move(tmp, _file);
        }

        /// <summary>Turning the option off: the chain goes.</summary>
        public void Clear()
        {
            _heads.Clear();
            foreach (string p in Directory.GetFiles(_dir, "chain*")) try { File.Delete(p); } catch (IOException) { }
        }
    }
}
