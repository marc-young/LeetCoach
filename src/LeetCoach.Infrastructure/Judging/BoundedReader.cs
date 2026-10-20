using System.Text;

namespace LeetCoach.Infrastructure.Judging;

/// <summary>
/// Reads a child process's output without trusting it: lines longer than a limit are dropped rather than
/// buffered, so a solution that floods its stdout can't exhaust the server's memory.
/// </summary>
internal static class BoundedReader
{
    public static async Task ReadLinesAsync(TextReader reader, int maxLineChars, Action<string> onLine, CancellationToken cancellationToken)
    {
        var buffer = new char[8192];
        var line = new StringBuilder();
        var tooLong = false;
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != '\n')
                {
                    continue;
                }

                Append(line, buffer.AsSpan(start, i - start), maxLineChars, ref tooLong);
                if (!tooLong)
                {
                    onLine(line.ToString().TrimEnd('\r'));
                }

                line.Clear();
                tooLong = false;
                start = i + 1;
            }

            Append(line, buffer.AsSpan(start, read - start), maxLineChars, ref tooLong);
        }

        if (line.Length > 0 && !tooLong)
        {
            onLine(line.ToString().TrimEnd('\r'));
        }
    }

    /// <summary>Reads everything, keeping at most <paramref name="maxChars"/> characters.</summary>
    public static async Task<string> ReadHeadAsync(TextReader reader, int maxChars, CancellationToken cancellationToken)
    {
        var buffer = new char[4096];
        var head = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            var room = maxChars - head.Length;
            if (room > 0)
            {
                head.Append(buffer, 0, Math.Min(room, read));
            }
        }

        return head.ToString();
    }

    private static void Append(StringBuilder line, ReadOnlySpan<char> chunk, int maxLineChars, ref bool tooLong)
    {
        if (tooLong)
        {
            return;
        }

        if (line.Length + chunk.Length > maxLineChars)
        {
            line.Clear();
            tooLong = true;
            return;
        }

        line.Append(chunk);
    }
}
