# SQL has its own Verification Profile

ADR 0008 expected no third Verification Profile soon: "A new Problem Set picks an existing profile unless its Problems can't meet either." The SQL Problem Set's Problems can't meet either, so it gets a third, **Relational**.

- **Algorithmic** needs a Brute Force that exceeds the Time Limit on a large case. A Problem's tables are small, so a slow query can't time out. Large tables would make every Run slow without testing what SQL interviews test.
- **Fluency** needs at least one Answer Rule and a Plain Solution that breaks it. Interview SQL isn't about idiom: the skill is getting exactly the right rows when there are NULLs, ties, duplicates and rows with no match. A rule such as "no window functions" would be invented to satisfy the profile, and it would teach the wrong lesson.

**Relational** keeps ADR 0008's two goals, with different evidence:

- **Independent cross-check**: an **Alternative Solution**, written by a different method from the Reference Solution (e.g. a correlated subquery where the Reference Solution uses a window function), must agree with every Test Case. It does the Brute Force's and the Plain Solution's job of confirming the expected outputs.
- **The Problem measures the skill**: each Problem carries 2–4 **Plausible Mistakes**. These are realistic wrong queries (an `INNER JOIN` where a `LEFT JOIN` is needed, `RANK` for `DENSE_RANK`, `= NULL`, `COUNT(*)` for `COUNT(column)`), and each must fail at least one hidden Test Case. This proves the hidden cases catch the bugs the Pattern is about, as `CatalogueCultureTests` proves LINQ's cases catch culture-naive variants (ADR 0009).

## Consequences

- `CatalogueTests`, `DraftValidator`, `ProblemVerifier` and the generation prompt branch three ways. The profile still belongs to the Problem Set, not the Problem.
- A Relational Problem has no Brute Force, no Plain Solution and no Answer Rules. The Brute Force and the Plain Solution keep their meanings, rather than being stretched to cover the Alternative Solution.
- Plausible Mistakes are only as good as the imagination of whoever wrote them. A bug that nobody listed can still pass. That is the same limit ADR 0009 accepts for culture variants.
- Like Fluency, Relational can't test speed. A SQL Problem about performance (indexes, sargability) would need a different design.
- The judge depends on SQL Server LocalDB. Without it, the SQL Problem Set can't be turned on, and its tests are skipped with a reason.
