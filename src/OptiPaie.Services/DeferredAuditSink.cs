using System.Collections.Generic;
using OptiPaie.Core.Auditing;

namespace OptiPaie.Services
{
    /// <summary>
    /// 1.53.0 - holds the audit entries recorded while a write transaction is open, and writes them
    /// once it is committed. The journal writes on its OWN connection: called inside an open SQLite
    /// write transaction it waited the full busy timeout (30 s) for every entry and then lost it - a
    /// 50-row import took about 50 minutes, a recruitment hire about a minute. Discarded on rollback,
    /// so nothing is journaled for a write that did not happen.
    /// </summary>
    internal sealed class DeferredAuditSink : IAuditSink
    {
        private readonly IAuditSink _target;
        private readonly List<Entry> _queue = new List<Entry>();

        public DeferredAuditSink(IAuditSink target)
        {
            _target = target ?? NullAuditSink.Instance;
        }

        public void Record(string entityType, long entityId, AuditAction action, string summary,
            string oldValue = null, string newValue = null)
        {
            _queue.Add(new Entry(entityType, entityId, action, summary, oldValue, newValue));
        }

        /// <summary>Writes every held entry to the real journal (call AFTER the commit).</summary>
        public void Flush()
        {
            foreach (Entry e in _queue)
            {
                _target.Record(e.EntityType, e.EntityId, e.Action, e.Summary, e.OldValue, e.NewValue);
            }
            _queue.Clear();
        }

        private sealed class Entry
        {
            public Entry(string entityType, long entityId, AuditAction action, string summary, string oldValue, string newValue)
            {
                EntityType = entityType; EntityId = entityId; Action = action; Summary = summary; OldValue = oldValue; NewValue = newValue;
            }

            public readonly string EntityType;
            public readonly long EntityId;
            public readonly AuditAction Action;
            public readonly string Summary;
            public readonly string OldValue;
            public readonly string NewValue;
        }
    }
}
