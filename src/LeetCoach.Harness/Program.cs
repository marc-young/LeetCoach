using System.Reflection;

namespace LeetCoach.Harness;

/// <summary>
/// The child process's entry point: <c>dotnet exec --runtimeconfig &lt;config&gt; LeetCoach.Harness.dll &lt;solution.bin&gt; [&lt;solution.pdb&gt;]</c>.
/// The compiled solution is loaded from bytes rather than from a .dll on disk: Windows application-control
/// policies (e.g. Smart App Control) can refuse to load a freshly written, unsigned DLL.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("Usage: LeetCoach.Harness <solution.bin> [<solution.pdb>]");
            return HarnessExitCodes.Fatal;
        }

        Assembly solution;
        try
        {
            var image = File.ReadAllBytes(args[0]);
            var symbols = args.Length == 2 && File.Exists(args[1]) ? File.ReadAllBytes(args[1]) : null;
            solution = symbols is null ? Assembly.Load(image) : Assembly.Load(image, symbols);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            Console.Error.WriteLine($"LeetCoach harness: couldn't load the solution: {ex.Message}");
            return HarnessExitCodes.Fatal;
        }

        return HarnessHost.Run(solution);
    }
}
