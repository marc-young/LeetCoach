using LeetCoach.Core.Judging;
using LeetCoach.Infrastructure.Judging.Sql;

namespace LeetCoach.Infrastructure.Judging;

/// <summary>
/// The app's <see cref="ICodeRunner"/>: a request with a schema is a SQL Problem's query and goes to SQL Server (spec §13.3);
/// anything else is C# and goes to the harness (spec §7.2). Both share one <see cref="JudgeGate"/>, so runs never overlap.
/// </summary>
internal sealed class JudgeRouter(ChildProcessCodeRunner csharp, SqlQueryRunner sql) : ICodeRunner
{
    public Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Schema is null ? csharp.RunAsync(request, cancellationToken) : sql.RunAsync(request, cancellationToken);
    }
}
