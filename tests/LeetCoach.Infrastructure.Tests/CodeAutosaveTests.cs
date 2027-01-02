using LeetCoach.Core.Attempts;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using LeetCoach.Infrastructure.Persistence;
using LeetCoach.Web.Components.Workspace;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

public sealed class CodeAutosaveTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_edit_whose_save_threw_is_saved_by_the_next_flush()
    {
        await using var world = await World.CreateAsync();
        await world.FailToSaveAsync();

        await world.Autosave.FlushAsync();

        Assert.Equal("typed", await world.SavedCodeAsync());
        Assert.False(world.Autosave.IsDirty);
    }

    [Fact]
    public async Task An_edit_whose_save_threw_is_saved_on_leaving()
    {
        await using var world = await World.CreateAsync();
        await world.FailToSaveAsync();

        await world.Autosave.DisposeAsync();

        Assert.Equal("typed", await world.SavedCodeAsync());
    }

    [Fact]
    public async Task An_edit_made_during_a_save_stays_unsaved()
    {
        await using var world = await World.CreateAsync();
        world.Autosave.IsDirty = true;
        world.Attempts.WhileSaving = () => world.Autosave.IsDirty = true;

        await world.Autosave.FlushAsync();

        Assert.True(world.Autosave.IsDirty);
    }

    [Fact]
    public async Task Code_saved_by_a_run_is_not_written_again_over_newer_code()
    {
        await using var world = await World.CreateAsync();
        world.Autosave.IsDirty = true;

        world.Autosave.MarkSaved(world.Autosave.Edits);
        await world.SaveElsewhereAsync("newer");
        await world.Autosave.DisposeAsync();

        Assert.Equal("newer", await world.SavedCodeAsync());
    }

    [Fact]
    public async Task An_edit_made_during_a_run_stays_unsaved()
    {
        await using var world = await World.CreateAsync();
        world.Autosave.IsDirty = true;
        var judged = world.Autosave.Edits;

        world.Autosave.IsDirty = true;
        world.Autosave.MarkSaved(judged);

        Assert.True(world.Autosave.IsDirty);
    }

    /// <summary>An open Attempt whose saved code is "starter", and an editor holding "typed".</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly TestDatabase _database;
        private readonly int _attemptId;

        private World(TestDatabase database, FailingAttemptStore attempts, AttemptSession session)
        {
            _database = database;
            _attemptId = session.Attempt!.Id;
            Attempts = attempts;
            Autosave = new CodeAutosave(session, () => Task.FromResult<string?>("typed"), _ => Task.CompletedTask, NullLogger.Instance);
        }

        public FailingAttemptStore Attempts { get; }

        public CodeAutosave Autosave { get; }

        public static async Task<World> CreateAsync()
        {
            var database = await TestDatabase.CreateAsync();
            var problem = await SeedAsync(database);
            var attempts = new FailingAttemptStore(new EfAttemptStore(database.Contexts));
            var workspace = new WorkspaceService(
                new EfProblemStore(database.Contexts), attempts, Runner.Create(), new FixedClock(DateTime.UtcNow), new PauseBroadcast());
            var session = new AttemptSession(workspace, _ => { }, () => { }, Token);
            Assert.NotNull(await session.EnsureAttemptAsync(problem, "starter"));
            return new World(database, attempts, session);
        }

        /// <summary>Makes an edit whose first save throws.</summary>
        public async Task FailToSaveAsync()
        {
            Autosave.IsDirty = true;
            Attempts.FailuresRemaining = 1;

            await Assert.ThrowsAsync<IOException>(Autosave.FlushAsync);

            Assert.True(Autosave.IsDirty);
            Assert.Equal("starter", await SavedCodeAsync());
        }

        public async Task<string> SavedCodeAsync() => (await Attempts.GetAsync(_attemptId, Token))!.CurrentCode;

        /// <summary>Saves code as another tab would: not through this <see cref="Autosave" />.</summary>
        public async Task SaveElsewhereAsync(string code)
        {
            var attempt = (await Attempts.GetAsync(_attemptId, Token))!;
            attempt.SaveCode(code, DateTime.UtcNow);
            Assert.True(await Attempts.TryUpdateAsync(attempt, Token));
        }

        public async ValueTask DisposeAsync()
        {
            await Autosave.DisposeAsync();
            await _database.DisposeAsync();
        }

        private static async Task<Problem> SeedAsync(TestDatabase database)
        {
            await using var db = await database.Contexts.CreateDbContextAsync(Token);
            var problem = new Problem
            {
                Slug = "s",
                Status = ProblemStatus.Accepted,
                Title = "T",
                StatementMarkdown = "x",
                ReferenceSolution = "x",
                ExpectedMinutes = 20,
                TimeLimitMs = 1000,
                Signature = Runner.IntToInt,
                Patterns = [new ProblemPattern { Pattern = new Pattern { Slug = "p", Name = "P" } }],
            };
            db.Add(problem);
            await db.SaveChangesAsync(Token);
            return problem;
        }
    }

    /// <summary>The real store, except that a save can be made to throw or to be interrupted.</summary>
    private sealed class FailingAttemptStore(IAttemptStore store) : IAttemptStore
    {
        public int FailuresRemaining { get; set; }

        public Action? WhileSaving { get; set; }

        public Task<Attempt?> GetAsync(int id, CancellationToken cancellationToken) => store.GetAsync(id, cancellationToken);

        public Task<Attempt?> GetLatestForProblemAsync(int problemId, CancellationToken cancellationToken) =>
            store.GetLatestForProblemAsync(problemId, cancellationToken);

        public Task<IReadOnlyList<Attempt>> ListOpenAsync(CancellationToken cancellationToken) => store.ListOpenAsync(cancellationToken);

        public Task<IReadOnlyList<Attempt>> ListAsync(CancellationToken cancellationToken) => store.ListAsync(cancellationToken);

        public Task<Attempt> AddOrGetOpenAsync(Attempt attempt, CancellationToken cancellationToken) =>
            store.AddOrGetOpenAsync(attempt, cancellationToken);

        public Task<bool> TryUpdateAsync(Attempt attempt, CancellationToken cancellationToken)
        {
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new IOException("The database is unavailable.");
            }

            WhileSaving?.Invoke();
            return store.TryUpdateAsync(attempt, cancellationToken);
        }
    }
}
