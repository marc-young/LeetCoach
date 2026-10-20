using System.Text;

namespace LeetCoach.Harness;

/// <summary>Captures a solution's console output, keeping at most <c>limit</c> characters.</summary>
public sealed class BoundedTextWriter(int limit) : TextWriter
{
    private readonly StringBuilder _buffer = new();
    private readonly Lock _gate = new();
    private bool _truncated;

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_gate)
        {
            if (_buffer.Length < limit)
            {
                _buffer.Append(value);
            }
            else
            {
                _truncated = true;
            }
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
        {
            return;
        }

        lock (_gate)
        {
            var room = limit - _buffer.Length;
            if (value.Length <= room)
            {
                _buffer.Append(value);
            }
            else
            {
                _buffer.Append(value, 0, Math.Max(room, 0));
                _truncated = true;
            }
        }
    }

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    /// <summary>Returns what was captured since the last call, and clears it.</summary>
    public (string Text, bool Truncated) Take()
    {
        lock (_gate)
        {
            var result = (_buffer.ToString(), _truncated);
            _buffer.Clear();
            _truncated = false;
            return result;
        }
    }
}
