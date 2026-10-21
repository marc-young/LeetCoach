using LeetCoach.Core.Attempts;
using LeetCoach.Core.Scheduling;

namespace LeetCoach.Core.Tests;

/// <summary>
/// FSRS-6 checked against the reference implementation. The vectors were produced by py-fsrs 6.3.2 with
/// <c>Scheduler(learning_steps=(), relearning_steps=(), enable_fuzzing=False)</c>, reviewing at midnight UTC
/// on the given day offsets, and record the state after each review.
/// </summary>
public sealed class FsrsTests
{
    private const double Tolerance = 1e-9;

    /// <summary>One review: day offset, grade (1–4), retrievability just before it, then the resulting state and interval.</summary>
    public sealed record Review(int Day, int Grade, double RetrievabilityBefore, double Stability, double Difficulty, int IntervalDays);

    public sealed record History(double DesiredRetention, Review[] Steps);

    private static readonly Dictionary<string, History> Vectors = new()
    {
        ["good_at_every_due_date"] = new(0.9,
        [
            new(0, 3, 0.0, 2.3065, 2.118103970459016, 2),
            new(2, 3, 0.9094932559773545, 10.964332335820698, 2.111214235785395, 11),
            new(13, 3, 0.8997767176252718, 46.28021728755693, 2.1043313908464483, 46),
            new(59, 3, 0.9004166937961716, 162.86220163874916, 2.0974554287524403, 163),
            new(222, 3, 0.8999418855553695, 497.4471936002745, 2.0905863426205262, 497),
            new(719, 3, 0.9000617768063983, 1345.52877754259, 2.083724125574744, 1346),
            new(2065, 3, 0.8999759422592774, 3292.2795956995105, 2.0768687707460076, 3292),
            new(5357, 3, 0.9000058345801907, 7397.830529065618, 2.0700202712721, 7398),
        ]),
        ["first_again"] = new(0.9, [new(0, 1, 0.0, 0.212, 6.4133, 1)]),
        ["first_hard"] = new(0.9, [new(0, 2, 0.0, 1.2931, 5.112170705601056, 1)]),
        ["first_good"] = new(0.9, [new(0, 3, 0.0, 2.3065, 2.118103970459016, 2)]),
        ["first_easy"] = new(0.9, [new(0, 4, 0.0, 8.2956, 1.0, 8)]),
        ["mixed_on_time"] = new(0.9,
        [
            new(0, 3, 0.0, 2.3065, 2.118103970459016, 2),
            new(2, 3, 0.9094932559773545, 10.964332335820698, 2.111214235785395, 11),
            new(9, 2, 0.9277904444502333, 26.09513740710866, 4.748284761594571, 26),
            new(20, 1, 0.9480609061154428, 2.027833279547685, 8.259025282096594, 2),
            new(21, 3, 0.9410006608383433, 3.5726250487285287, 8.245994626111335, 4),
            new(25, 4, 0.8920510602406868, 12.269218570540769, 7.645116136105004, 12),
            new(60, 3, 0.8140616035781644, 40.38831821578908, 7.6326993892657375, 40),
        ]),
        ["early_and_late"] = new(0.9,
        [
            new(0, 3, 0.0, 2.3065, 2.118103970459016, 2),
            new(1, 3, 0.9468474993825461, 7.31530074407728, 2.111214235785395, 7),
            new(30, 3, 0.7829934868762436, 64.54411078585885, 2.1043313908464483, 65),
            new(31, 4, 0.9976781980411378, 71.00442211489595, 1.0, 71),
            new(200, 1, 0.8305612258270605, 4.0763504440258185, 7.0269895692968385, 4),
            new(201, 2, 0.9673142538437272, 5.397350886401659, 8.011605503110008, 5),
        ]),
        ["same_day_repeats"] = new(0.9,
        [
            new(0, 1, 0.0, 0.212, 6.4133, 1),
            new(0, 2, 1.0, 0.212, 7.604209769076838, 1),
            new(0, 3, 1.0, 0.24668918777567272, 7.5918339286046, 1),
            new(0, 4, 1.0, 0.48892083828453853, 6.772365417380022, 1),
            new(1, 1, 0.84394401413291, 0.18821076617752464, 8.924326829904814, 1),
            new(1, 1, 1.0, 0.07458482892561376, 9.631661912864107, 1),
            new(3, 3, 0.600582858083322, 0.4573679660523815, 9.61725862024808, 1),
        ]),
        ["long_gaps"] = new(0.9,
        [
            new(0, 4, 0.0, 8.2956, 1.0, 8),
            new(100, 4, 0.6748012021535356, 218.1184088572984, 1.0, 218),
            new(1000, 3, 0.7791434337987315, 1329.6190002513151, 1.0, 1330),
            new(5000, 1, 0.8091282295503085, 11.433935525803026, 7.0269895692968385, 11),
            new(5001, 3, 0.9873953351728284, 13.418800922722138, 7.0151909490243805, 13),
        ]),
        ["retention_80"] = new(0.8,
        [
            new(0, 3, 0.0, 2.3065, 2.118103970459016, 8),
            new(3, 3, 0.8809479557659419, 13.826903694354568, 2.111214235785395, 46),
            new(10, 2, 0.9397486038241063, 29.071234551936158, 4.748284761594571, 96),
            new(11, 1, 0.9948988439984007, 1.9670754474660064, 8.259025282096594, 7),
            new(14, 3, 0.8684966558064265, 5.423602556534254, 8.245994626111335, 18),
            new(40, 4, 0.7646245948854199, 33.705896500523295, 7.645116136105004, 112),
        ]),
        ["retention_95"] = new(0.95,
        [
            new(0, 2, 0.0, 1.2931, 5.112170705601056, 1),
            new(1, 3, 0.9166697187203525, 4.546029441066125, 5.102286904192293, 2),
            new(4, 3, 0.9259510055604501, 12.771010244571965, 5.0924129865849395, 5),
            new(9, 4, 0.9511426674700005, 36.60814827680854, 3.4377544695532896, 15),
            new(30, 1, 0.9335091521348254, 2.447514145318248, 7.828262886708613, 1),
            new(31, 3, 0.9493817010246894, 4.2354265087727905, 7.8156629931187425, 2),
        ]),
        ["hard_streak"] = new(0.9,
        [
            new(0, 2, 0.0, 1.2931, 5.112170705601056, 1),
            new(1, 2, 0.9166697187203525, 3.2494117658571677, 6.7404595108297, 3),
            new(3, 2, 0.9297850712910951, 5.806148601183973, 7.821393497998797, 6),
            new(6, 2, 0.9387618560572756, 8.495662233239774, 8.538967850205447, 8),
            new(12, 2, 0.9220751416036491, 12.159091220662743, 9.015327144165033, 12),
            new(25, 2, 0.895340321103071, 17.56667759161427, 9.331556641838505, 18),
        ]),
        ["easy_streak"] = new(0.9,
        [
            new(0, 4, 0.0, 8.2956, 1.0, 8),
            new(8, 4, 0.9024733005284542, 65.62422616189994, 1.0, 66),
            new(40, 4, 0.9415303690925813, 255.2647145745006, 1.0, 255),
            new(200, 4, 0.9287980631197357, 975.3054047384326, 1.0, 975),
            new(1200, 4, 0.8982729620550336, 4158.0520528014795, 1.0, 4158),
        ]),
    };

    public static TheoryData<string> VectorNames => [.. Vectors.Keys];

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void Each_review_matches_the_reference_implementation(string name)
    {
        var history = Vectors[name];
        var fsrs = new Fsrs(FsrsParameters.Default, history.DesiredRetention);
        MemoryState? state = null;
        var lastDay = 0;

        foreach (var step in history.Steps)
        {
            var grade = (Grade)step.Grade;
            if (state is null)
            {
                state = fsrs.First(grade);
            }
            else
            {
                var elapsed = step.Day - lastDay;
                AssertClose(step.RetrievabilityBefore, fsrs.Retrievability(elapsed, state.Stability), $"{name} day {step.Day} retrievability");
                state = fsrs.Next(state, grade, elapsed);
            }

            AssertClose(step.Stability, state.Stability, $"{name} day {step.Day} stability");
            AssertClose(step.Difficulty, state.Difficulty, $"{name} day {step.Day} difficulty");
            Assert.Equal(step.IntervalDays, fsrs.NextIntervalDays(state.Stability));
            lastDay = step.Day;
        }
    }

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void Replaying_attempts_gives_the_same_schedule_as_reviewing_directly(string name)
    {
        // Days are local calendar days: an Attempt late in the evening and one the next morning are a day apart.
        var history = Vectors[name];
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test+10", TimeSpan.FromHours(10), "Test+10", "Test+10");
        var start = new DateTime(2025, 12, 31, 14, 30, 0, DateTimeKind.Utc); // 00:30 local on 1 Jan 2026
        var evidence = history.Steps.Select((s, i) => new ReviewEvidence(
            i + 1, 1, start.AddDays(s.Day).AddMinutes(i), OutcomeFor(s.Grade), IsTarget: true));

        var schedule = PatternSchedule.Replay(evidence, new Fsrs(FsrsParameters.Default, history.DesiredRetention), zone);

        Assert.Equal(history.Steps.Length, schedule.Steps.Count);
        var last = history.Steps[^1];
        AssertClose(last.Stability, schedule.State!.Stability, "stability");
        AssertClose(last.Difficulty, schedule.State.Difficulty, "difficulty");
        Assert.Equal(new DateOnly(2026, 1, 1).AddDays(last.Day + last.IntervalDays), schedule.Due);
    }

    [Fact]
    public void Retrievability_is_one_on_the_day_and_falls_to_the_desired_retention_at_the_interval()
    {
        var fsrs = new Fsrs(FsrsParameters.Default, 0.9);

        Assert.Equal(1.0, fsrs.Retrievability(0, 10));
        Assert.Equal(0.9, fsrs.Retrievability(10, 10), 12); // Stability is defined as the days until R = 90%.
        Assert.True(fsrs.Retrievability(30, 10) < fsrs.Retrievability(20, 10));
    }

    [Fact]
    public void Intervals_are_at_least_a_day_and_capped()
    {
        var fsrs = new Fsrs(FsrsParameters.Default, 0.9);

        Assert.Equal(1, fsrs.NextIntervalDays(Fsrs.MinStability));
        Assert.Equal(Fsrs.MaxIntervalDays, fsrs.NextIntervalDays(1e12));
        Assert.Equal(Fsrs.MaxIntervalDays, fsrs.NextIntervalDays(double.PositiveInfinity));
    }

    [Fact]
    public void Better_outcomes_never_give_shorter_intervals()
    {
        var fsrs = new Fsrs(FsrsParameters.Default, 0.9);
        foreach (var elapsed in new[] { 0, 1, 3, 10, 40 })
        {
            var start = fsrs.Next(fsrs.First(Grade.Good), Grade.Good, 2);
            var intervals = Enum.GetValues<Grade>().Select(g => fsrs.NextIntervalDays(fsrs.Next(start, g, elapsed).Stability)).ToList();
            Assert.Equal(intervals.Order(), intervals);
        }
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.99)]
    [InlineData(double.NaN)]
    public void Desired_retention_outside_the_supported_range_is_rejected(double retention)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Fsrs(FsrsParameters.Default, retention));
    }

    [Fact]
    public void Parameters_must_be_complete_and_finite()
    {
        Assert.Throws<ArgumentException>(() => new FsrsParameters([1, 2, 3]));
        var withNaN = Enumerable.Repeat(0.5, FsrsParameters.Count).ToArray();
        withNaN[3] = double.NaN;
        Assert.Throws<ArgumentException>(() => new FsrsParameters(withNaN));
    }

    [Fact]
    public void Each_outcome_maps_to_its_grade()
    {
        Assert.Equal(Grade.Again, OutcomeGrades.For(Outcome.Failed));
        Assert.Equal(Grade.Hard, OutcomeGrades.For(Outcome.Hinted));
        Assert.Equal(Grade.Good, OutcomeGrades.For(Outcome.Struggled));
        Assert.Equal(Grade.Easy, OutcomeGrades.For(Outcome.Clean));
    }

    private static Outcome OutcomeFor(int grade) => grade switch
    {
        1 => Outcome.Failed,
        2 => Outcome.Hinted,
        3 => Outcome.Struggled,
        _ => Outcome.Clean,
    };

    private static void AssertClose(double expected, double actual, string what) =>
        Assert.True(Math.Abs(expected - actual) <= Tolerance * Math.Max(1, Math.Abs(expected)), $"{what}: expected {expected:R}, got {actual:R}");
}
