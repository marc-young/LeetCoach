namespace LeetCoach.Core.Problems;

/// <summary>A set of <see cref="Difficulty"/> levels, such as the Practice Difficulties the Daily Plan offers (spec §5.6).</summary>
[Flags]
public enum Difficulties
{
    None = 0,
    Easy = 1,
    Medium = 2,
    Hard = 4,
    All = Easy | Medium | Hard,
}

public static class DifficultiesExtensions
{
    public static Difficulties ToSet(this Difficulty difficulty) => difficulty switch
    {
        Difficulty.Easy => Difficulties.Easy,
        Difficulty.Medium => Difficulties.Medium,
        Difficulty.Hard => Difficulties.Hard,
        _ => Difficulties.None,
    };

    public static bool Includes(this Difficulties set, Difficulty difficulty) => (set & difficulty.ToSet()) != Difficulties.None;

    /// <summary>The set with one level added or removed.</summary>
    public static Difficulties With(this Difficulties set, Difficulty difficulty, bool included) =>
        included ? set | difficulty.ToSet() : set & ~difficulty.ToSet();

    /// <summary>The levels in the set, easiest first.</summary>
    public static IReadOnlyList<Difficulty> Levels(this Difficulties set) => Enum.GetValues<Difficulty>().Where(d => set.Includes(d)).ToList();

    public static Difficulties ToSet(this IEnumerable<Difficulty> levels) =>
        levels.Aggregate(Difficulties.None, (set, level) => set | level.ToSet());

    /// <summary>At least one level, and nothing but known levels.</summary>
    public static bool IsValid(this Difficulties set) => set != Difficulties.None && (set & ~Difficulties.All) == Difficulties.None;

    /// <summary>
    /// A stored set that isn't valid (e.g. a hand-edited database) keeps its known levels, and an empty one means every
    /// level, so the plan never ends up offering nothing because of a bad value.
    /// </summary>
    public static Difficulties OrAll(this Difficulties set)
    {
        var known = set & Difficulties.All;
        return known == Difficulties.None ? Difficulties.All : known;
    }
}
