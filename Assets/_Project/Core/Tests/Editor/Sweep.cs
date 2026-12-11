using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace PoOlympic.Tests
{
    /// <summary>
    /// One test that runs the same check over a table (every phone, every build scene) instead of one case per row:
    /// the EditMode suite is capped at 100 runner cases (AGENTS.md). Each row still runs in isolation (its own
    /// try / catch, then <paramref name="after"/> as its TearDown) and every failing row is reported by name, not
    /// only the first; Assert.Multiple would stop at the first exception and skip the rows after it.
    /// </summary>
    public static class Sweep
    {
        public static void Each<T>(IEnumerable<T> rows, Func<T, string> name, Action<T> check, Action after = null)
        {
            var list = rows.ToList();
            Assert.IsNotEmpty(list, "nothing to check");
            var failed = new List<string>();
            foreach (var row in list)
            {
                try { check(row); }
                // Assert.Ignore / Inconclusive still end the whole test; a failed assert or any other exception fails one row
                catch (Exception e) when (e is AssertionException || e is not ResultStateException)
                {
                    failed.Add($"[{name(row)}] {e.Message.Trim()}");
                }
                finally { after?.Invoke(); }
            }
            if (failed.Count > 0) Assert.Fail($"{failed.Count} of {list.Count} failed:\n" + string.Join("\n", failed));
        }
    }
}
