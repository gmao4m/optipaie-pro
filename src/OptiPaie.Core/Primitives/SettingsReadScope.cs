using System;
using System.Collections.Generic;

namespace OptiPaie.Core.Primitives
{
    /// <summary>
    /// 1.64.0 (speed): while a payroll run or plan is open ON THIS THREAD, a setting read from the database
    /// is kept and given back instead of being read again (a 200-employee run read the same ~22 settings
    /// for every employee: 4 500 reads). Any setting written through the program forgets everything kept.
    /// Outside a scope nothing is kept: every other screen reads the database as before.
    /// </summary>
    public static class SettingsReadScope
    {
        [ThreadStatic] private static Dictionary<string, object> _kept;
        [ThreadStatic] private static int _depth;

        public static IDisposable Begin()
        {
            if (_depth++ == 0) _kept = new Dictionary<string, object>(StringComparer.Ordinal);
            return new End();
        }

        public static bool TryGet(string key, out object value)
        {
            value = null;
            return _kept != null && _kept.TryGetValue(key, out value);
        }

        public static void Keep(string key, object value)
        {
            if (_kept != null) _kept[key] = value;
        }

        /// <summary>A setting was written: nothing kept is trusted any more.</summary>
        public static void Forget()
        {
            _kept?.Clear();
        }

        private sealed class End : IDisposable
        {
            private bool _done;

            public void Dispose()
            {
                if (_done) return;
                _done = true;
                if (--_depth <= 0)
                {
                    _depth = 0;
                    _kept = null;
                }
            }
        }
    }
}
