# Solutions run under a fixed, non-English culture

The harness used to run in .NET's globalization-invariant mode (`"System.Globalization.Invariant": true` in the run's runtime config). In that mode, "String operations like Compare, IndexOf and LastIndexOf are always performed as ordinal" ([design doc](https://github.com/dotnet/runtime/blob/main/docs/design/features/globalization-invariant-mode.md)), and casing and number formatting use the invariant culture. So **culture-sensitive code always behaved as if it were culture-safe**, and the judge passed solutions that give different answers on a real machine. For example, `words.OrderBy(w => w)` passed *Shortest First*, whose statement asks for ordinal order (`"B"` before `"a"`). Under an en-US culture with ICU, that sort puts `"a"` first.

Using culture-safe APIs on purpose (`StringComparer.Ordinal`, `ToUpperInvariant`, `CultureInfo.InvariantCulture`, `StringComparison.OrdinalIgnoreCase`) is part of the fluency LeetCoach is meant to build, especially in the LINQ Problem Set. A judge that can't tell the difference trains the wrong habit.

**Decision.** Cultural data is switched on, and the harness sets the current culture, and the default culture for new threads, to **Turkish (`tr-TR`)** before any case runs, whatever the machine's own culture.

- One fixed culture keeps runs reproducible. The verdict never depends on the user's Windows settings.
- Turkish exposes the most common culture bugs in one go: `"i".ToUpper()` is `"İ"` (the "Turkish-I problem" in Microsoft's [string comparison guidance](https://learn.microsoft.com/en-us/dotnet/standard/base-types/best-practices-strings)), the default string comparer isn't ordinal, and the decimal separator is a comma, so `1.5.ToString()` gives `"1,5"`.
- The harness's own conversion of Test Case values to and from JSON already passes `CultureInfo.InvariantCulture` explicitly (enforced by the analyzers), so it is unaffected. `JudgeCultureTests` guards both halves.

## Consequences

- A culture bug is caught only when a Test Case exercises it, for example an `i` in a word that gets upper-cased, or mixed-case strings that get sorted. Problems whose statements specify ordinal order or invariant casing should include such a case.
- `CatalogueCultureTests` enforces this for the LINQ Catalogue. A LINQ Problem's Reference and Plain Solutions must make no culture-sensitive call. Every culture-naive variant of its Reference Solution must also fail a Test Case. The variants include `ToUpperInvariant` → `ToUpper`, `OrdinalIgnoreCase` → `CurrentCultureIgnoreCase`, an ordering without its `StringComparer.Ordinal`, and `InvariantCulture` → `CurrentCulture`. The test lists, with reasons, the few variants that no allowed input can expose. Under tr-TR these inputs expose a culture-naive variant:

  | Culture-naive code | Input that exposes it |
  | --- | --- |
  | Casing (`ToUpper`, `ToLower`) | an `i` or `I` |
  | Case-insensitive matching | an `I`/`i` pair |
  | Sorting | mixed case: culture order puts `"apple"` before `"Banana"`, ordinal order doesn't |
  | Case-sensitive `StartsWith`/`EndsWith` | only an ignorable character such as a soft hyphen (U+00AD) |
  | Integer parsing | nothing: tr-TR reads integers like the invariant culture |
- The failing case shows only expected vs actual (e.g. `PİNK` vs `PINK`). The culture is named in this ADR and in spec §7.2, not yet in the feedback itself.
- Loading ICU adds a small, constant start-up cost per run. It doesn't affect per-case timings or Time Limits.
- A Problem that genuinely wanted culture-aware behaviour would now be judged in Turkish. None does. Such a Problem would need its own culture setting.
