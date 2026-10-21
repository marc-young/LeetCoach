namespace LeetCoach.Core.Scheduling;

/// <summary>
/// FSRS's four ratings. They are the scheduler's vocabulary only: the UI talks about Outcomes
/// and never shows these names (spec §5.2).
/// </summary>
public enum Grade
{
    Again = 1,
    Hard = 2,
    Good = 3,
    Easy = 4,
}

/// <summary>What FSRS knows about a Pattern after a review: how long it lasts (days) and how hard it is (1–10).</summary>
public sealed record MemoryState(double Stability, double Difficulty);

/// <summary>FSRS-6's 21 model weights.</summary>
public sealed class FsrsParameters
{
    public const int Count = 21;

    private readonly double[] _weights;

    public FsrsParameters(IReadOnlyList<double> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (weights.Count != Count)
        {
            throw new ArgumentException($"FSRS-6 needs {Count} parameters, not {weights.Count}.", nameof(weights));
        }

        if (weights.Any(w => !double.IsFinite(w)))
        {
            throw new ArgumentException("Every FSRS parameter must be a finite number.", nameof(weights));
        }

        if (weights[0] <= 0 || weights[1] <= 0 || weights[2] <= 0 || weights[3] <= 0)
        {
            throw new ArgumentException("The initial stabilities (parameters 0–3) must be positive.", nameof(weights));
        }

        if (weights[20] is < 0.1 or > 0.8)
        {
            throw new ArgumentException("The decay (parameter 20) must be between 0.1 and 0.8.", nameof(weights));
        }

        _weights = [.. weights];
    }

    /// <summary>The published FSRS-6 defaults, as shipped by py-fsrs 6.</summary>
    public static FsrsParameters Default { get; } = new(
    [
        0.212, 1.2931, 2.3065, 8.2956, 6.4133, 0.8334, 3.0194, 0.001, 1.8722, 0.1666, 0.796,
        1.4835, 0.0614, 0.2629, 1.6483, 0.6014, 1.8729, 0.5425, 0.0912, 0.0658, 0.1542,
    ]);

    public double this[int index] => _weights[index];
}

/// <summary>
/// The FSRS-6 memory model (spec §5.3), a port of the reference implementation (py-fsrs 6) scheduling
/// without learning steps and without fuzzing, so that every review moves straight to whole-day intervals
/// and replays are deterministic. Time is measured in whole days.
/// </summary>
public sealed class Fsrs
{
    public const double MinStability = 0.001;

    public const double MinDifficulty = 1;

    public const double MaxDifficulty = 10;

    public const int MaxIntervalDays = 36_500;

    public const double MinDesiredRetention = 0.7;

    public const double MaxDesiredRetention = 0.97;

    private readonly FsrsParameters _w;
    private readonly double _decay;
    private readonly double _factor;

    public Fsrs(FsrsParameters parameters, double desiredRetention)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (!double.IsFinite(desiredRetention) || desiredRetention < MinDesiredRetention || desiredRetention > MaxDesiredRetention)
        {
            throw new ArgumentOutOfRangeException(
                nameof(desiredRetention), desiredRetention, $"Desired retention must be between {MinDesiredRetention} and {MaxDesiredRetention}.");
        }

        _w = parameters;
        DesiredRetention = desiredRetention;
        _decay = -parameters[20];
        _factor = Math.Pow(0.9, 1 / _decay) - 1;
    }

    public double DesiredRetention { get; }

    /// <summary>The probability of recalling something with this stability after this many days.</summary>
    public double Retrievability(double elapsedDays, double stability) =>
        Math.Pow(1 + (_factor * Math.Max(0, elapsedDays) / Math.Max(stability, MinStability)), _decay);

    /// <summary>Days until retrievability falls to the desired retention: at least 1, at most <see cref="MaxIntervalDays"/>.</summary>
    public int NextIntervalDays(double stability)
    {
        var interval = stability / _factor * (Math.Pow(DesiredRetention, 1 / _decay) - 1);
        if (double.IsNaN(interval))
        {
            return 1;
        }

        // Python's round() rounds halves to even; matching it keeps intervals identical to the reference.
        var rounded = Math.Round(Math.Min(interval, MaxIntervalDays), MidpointRounding.ToEven);
        return (int)Math.Clamp(rounded, 1, MaxIntervalDays);
    }

    /// <summary>The state after the very first review.</summary>
    public MemoryState First(Grade grade)
    {
        CheckGrade(grade);
        return new MemoryState(
            Math.Max(_w[(int)grade - 1], MinStability),
            ClampDifficulty(InitialDifficulty(grade)));
    }

    /// <summary>The state after a later review, <paramref name="elapsedDays"/> whole days after the previous one.</summary>
    public MemoryState Next(MemoryState state, Grade grade, int elapsedDays)
    {
        ArgumentNullException.ThrowIfNull(state);
        CheckGrade(grade);

        double stability;
        if (elapsedDays < 1)
        {
            stability = ShortTermStability(state.Stability, grade);
        }
        else
        {
            var retrievability = Retrievability(elapsedDays, state.Stability);
            stability = grade == Grade.Again
                ? ForgetStability(state, retrievability)
                : RecallStability(state, retrievability, grade);
        }

        return new MemoryState(Math.Max(stability, MinStability), NextDifficulty(state.Difficulty, grade));
    }

    private double InitialDifficulty(Grade grade) => _w[4] - Math.Exp(_w[5] * ((int)grade - 1)) + 1;

    private double NextDifficulty(double difficulty, Grade grade)
    {
        var delta = -_w[6] * ((int)grade - 3);
        var damped = difficulty + ((10.0 - difficulty) * delta / 9.0);

        // Mean reversion towards the initial difficulty of an Easy first review.
        var reverted = (_w[7] * InitialDifficulty(Grade.Easy)) + ((1 - _w[7]) * damped);
        return ClampDifficulty(reverted);
    }

    private double ShortTermStability(double stability, Grade grade)
    {
        var increase = Math.Exp(_w[17] * ((int)grade - 3 + _w[18])) * Math.Pow(stability, -_w[19]);
        if (grade != Grade.Again)
        {
            increase = Math.Max(increase, 1.0);
        }

        return stability * increase;
    }

    private double RecallStability(MemoryState state, double retrievability, Grade grade)
    {
        var hardPenalty = grade == Grade.Hard ? _w[15] : 1;
        var easyBonus = grade == Grade.Easy ? _w[16] : 1;
        return state.Stability * (1
            + (Math.Exp(_w[8])
               * (11 - state.Difficulty)
               * Math.Pow(state.Stability, -_w[9])
               * (Math.Exp((1 - retrievability) * _w[10]) - 1)
               * hardPenalty
               * easyBonus));
    }

    private double ForgetStability(MemoryState state, double retrievability)
    {
        var longTerm = _w[11]
            * Math.Pow(state.Difficulty, -_w[12])
            * (Math.Pow(state.Stability + 1, _w[13]) - 1)
            * Math.Exp((1 - retrievability) * _w[14]);
        var shortTerm = state.Stability / Math.Exp(_w[17] * _w[18]);
        return Math.Min(longTerm, shortTerm);
    }

    private static double ClampDifficulty(double difficulty) => Math.Clamp(difficulty, MinDifficulty, MaxDifficulty);

    private static void CheckGrade(Grade grade)
    {
        if (grade is < Grade.Again or > Grade.Easy)
        {
            throw new ArgumentOutOfRangeException(nameof(grade), grade, "Unknown grade.");
        }
    }
}
