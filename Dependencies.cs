using System.Text.RegularExpressions;

namespace ServerHat;

/// What "Install dependencies" will run for a Python server that stopped on a missing module.
internal sealed record InstallPlan(
    /// Commands to run in the server's folder, in order: the program, then its arguments.
    List<List<string>> Steps,
    /// The server's command and arguments afterwards, or null if it already runs from a virtual environment.
    string? NewCommand,
    List<string> NewArgs,
    /// The lines of requirements.txt, shown to the user before anything is installed.
    List<string> Requirements);

/// Installs only what the project's own requirements.txt lists. A package name is never
/// guessed from an error message: the name of a module often isn't the name of its package,
/// and a wrong guess can install something harmful.
internal static class Dependencies
{
    public const string VenvPython = @".venv\Scripts\python.exe";

    /// Whether the latest run printed a missing-module error.
    public static bool IsMissingModule(IEnumerable<string> lines)
    {
        foreach (var line in lines.Reverse())
        {
            if (line.Contains("ModuleNotFoundError: No module named")) return true;
            if (line.StartsWith("=== ") && line.Contains(" Starting in ")) break;
        }
        return false;
    }

    /// python, python3, python3.12 and the py launcher, with or without .exe.
    public static bool IsPython(string command)
    {
        var name = command.Trim().Split('\\', '/').Last();
        return Regex.IsMatch(name, @"^(python(3(\.\d+)?)?|py)(\.exe)?$", RegexOptions.IgnoreCase);
    }

    /// Null when ServerHat can't safely help: not a Python command, or no requirements.txt.
    public static InstallPlan? PlanFor(ServerConfig server)
    {
        if (!IsPython(server.Command)) return null;
        var folder = server.WorkingDirectory;
        List<string> requirements;
        try
        {
            requirements = File.ReadAllLines(Path.Combine(folder, "requirements.txt"))
                .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        if (requirements.Count == 0) return null;

        static List<string> Install(string python) => [python, "-m", "pip", "install", "-r", "requirements.txt"];

        var command = Paths.Expand(server.Command.Trim());
        if (command.IndexOfAny(['\\', '/']) >= 0)
        {
            var bin = Path.GetDirectoryName(Path.Combine(folder, command));
            var environment = bin is null ? null : Path.GetDirectoryName(bin);
            if (environment is not null && File.Exists(Path.Combine(environment, "pyvenv.cfg")))
                return new InstallPlan([Install(server.Command)], null, server.Args.ToList(), requirements);
        }

        // "py -3.12 app.py": the version picks which Python makes the environment, and the
        // environment's python.exe doesn't take it.
        var isLauncher = Regex.IsMatch(command, @"(^|[\\/])py(\.exe)?$", RegexOptions.IgnoreCase);
        var version = isLauncher ? server.Args.TakeWhile(a => Regex.IsMatch(a, @"^-\d")).ToList() : [];
        var steps = new List<List<string>>();
        if (!File.Exists(Path.Combine(folder, VenvPython)))
            steps.Add([server.Command, .. version, "-m", "venv", ".venv"]);
        steps.Add(Install(VenvPython));
        return new InstallPlan(steps, VenvPython, server.Args.Skip(version.Count).ToList(), requirements);
    }
}
