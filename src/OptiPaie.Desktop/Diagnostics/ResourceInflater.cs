using System;
using System.Collections.Generic;
using System.Windows;

namespace OptiPaie.Desktop.Diagnostics
{
    /// <summary>
    /// 1.73.0 — SPEED. The program's shared colours, styles and icons (App.xaml and the Theme dictionaries) are read
    /// from the compiled XAML lazily: an entry stays "deferred" until something first asks for it. While it is deferred,
    /// every element on screen that refers to it with {DynamicResource} is put on a waiting list, and WPF clears that list
    /// one element at a time with a linear search - so a screen with thousands of cells pays a cost that grows with the
    /// SQUARE of its size. Measured on 1.72.0 with 300 employees: « Évaluation & promotions » 21-58 s, nearly all of it
    /// in DeferredResourceReference.RemoveFromDictionary.
    /// Reading every entry once, before any screen is built, makes them ordinary values: no waiting list, no search.
    /// It costs a few milliseconds once; every later call is a dictionary lookup. Run again after a theme dictionary is
    /// added (ThemeManager) because its entries start deferred too.
    /// </summary>
    public static class ResourceInflater
    {
        public static int Inflate(Application app)
        {
            if (app == null) return 0;
            try { return Inflate(app.Resources, new HashSet<ResourceDictionary>()); }
            catch (Exception ex)
            {
                // A speed measure must never stop the program: the resources still load on demand as before.
                System.Diagnostics.Debug.WriteLine("ResourceInflater: " + ex);
                return 0;
            }
        }

        private static int Inflate(ResourceDictionary dictionary, HashSet<ResourceDictionary> seen)
        {
            if (dictionary == null || !seen.Add(dictionary)) return 0;
            int n = 0;
            foreach (ResourceDictionary merged in dictionary.MergedDictionaries) n += Inflate(merged, seen);
            var keys = new List<object>();
            foreach (object key in dictionary.Keys) keys.Add(key);
            foreach (object key in keys)
            {
                try { _ = dictionary[key]; n++; }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine("ResourceInflater " + key + ": " + ex.Message); }
            }
            return n;
        }
    }
}
