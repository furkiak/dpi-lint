using System.Reflection;
using System.Text.Json;

namespace DpiLint;

public static class Program
{
    private const string Usage = """
        dpi-lint: finds high-DPI bugs in WPF and WinForms code.

        Usage: dpi-lint [path] [options]

          path                   Folder, solution folder or single file (default: current folder)
          -t, --target <screen>  Screen to check window sizes against (default: 1920x1080@200%)
          -f, --format <fmt>     text (default), json, sarif or github (annotations on the pull request)
          -o, --output <file>    Write the report to a file instead of the console
              --ignore <ids>     Comma-separated rules to skip, e.g. DPI033,DPI031
              --fail-on <level>  error (default), warning, info or none: the exit code is 1 when a finding
                                 at this level or above is found
              --rules            List the rules
          -h, --help             Show this help
          -v, --version          Show the version

        Suppress a finding with a comment on the same line, or the line above:
          // dpi-lint-disable-line DPI033      <!-- dpi-lint-disable DPI010 -->
        """;

    public static int Main(string[] args)
    {
        try
        {
            return Run(args, Console.Out);
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine($"dpi-lint: {e.Message}");
            return 2;
        }
        catch (FormatException e)
        {
            Console.Error.WriteLine($"dpi-lint: {e.Message}");
            return 2;
        }
    }

    public static int Run(string[] args, TextWriter stdout)
    {
        string path = ".";
        string format = "text";
        string? output = null;
        var target = Target.Default;
        var ignored = new List<string>();
        Severity? failOn = Severity.Error;

        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "-h" or "--help" or "/?":
                    stdout.WriteLine(Usage);
                    return 0;
                case "-v" or "--version":
                    stdout.WriteLine(Version);
                    return 0;
                case "--rules":
                    foreach (var r in Rules.All)
                        stdout.WriteLine($"{r.Id}  {r.Severity,-7}  {r.Title}");
                    return 0;
                case "-t" or "--target":
                    target = Target.Parse(Next());
                    break;
                case "-f" or "--format":
                    format = Next().ToLowerInvariant();
                    if (format is not ("text" or "json" or "sarif" or "github"))
                        throw new ArgumentException($"Unknown format '{format}'. Use text, json, sarif or github.");
                    break;
                case "-o" or "--output":
                    output = Next();
                    break;
                case "--ignore":
                    ignored.AddRange(Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "--fail-on":
                    failOn = Next().ToLowerInvariant() switch
                    {
                        "error" => Severity.Error,
                        "warning" => Severity.Warning,
                        "info" => Severity.Info,
                        "none" => null,
                        var v => throw new ArgumentException($"Unknown --fail-on level '{v}'."),
                    };
                    break;
                default:
                    if (args[i].StartsWith('-'))
                        throw new ArgumentException($"Unknown option '{args[i]}'. See --help.");
                    path = args[i];
                    break;
            }
        }

        if (!Directory.Exists(path) && !File.Exists(path))
            throw new ArgumentException($"'{path}' does not exist.");

        var scanner = new Scanner(target, ignored);
        var findings = scanner.Scan(path);
        string baseDir = BaseFolder(path);

        string report = format switch
        {
            "json" => Report.Json(findings, baseDir, target),
            "sarif" => Report.Sarif(findings, baseDir),
            "github" => Report.GitHub(findings, baseDir),
            _ => Report.Text(findings, baseDir, target, scanner.FilesScanned, output == null && !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") == null),
        };

        if (output != null)
            File.WriteAllText(output, report);
        else
            stdout.Write(report);

        return failOn is { } level && findings.Any(f => f.Rule.Severity >= level) ? 1 : 0;
    }

    /// <summary>
    /// Reports name files from the current folder, so that GitHub and editors find them when only a part of a repository is
    /// scanned. A folder somewhere else is its own start.
    /// </summary>
    private static string BaseFolder(string path)
    {
        string full = Path.GetFullPath(path), current = Directory.GetCurrentDirectory();
        string fromCurrent = Path.GetRelativePath(current, full);
        bool inside = !Path.IsPathRooted(fromCurrent) && fromCurrent != ".." && !fromCurrent.StartsWith(".." + Path.DirectorySeparatorChar);
        return inside ? current : Directory.Exists(full) ? full : Path.GetDirectoryName(full)!;
    }

    public static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
}

internal static class Report
{
    private static string Rel(string file, string baseDir) =>
        Path.GetRelativePath(baseDir, file).Replace('\\', '/');

    public static string Text(List<Finding> findings, string baseDir, Target target, int files, bool color)
    {
        string C(string text, string code) => color ? $"\u001b[{code}m{text}\u001b[0m" : text;
        var sb = new System.Text.StringBuilder();

        foreach (var f in findings)
        {
            var (label, code) = f.Rule.Severity switch
            {
                Severity.Error => ("error  ", "31"),
                Severity.Warning => ("warning", "33"),
                _ => ("info   ", "36"),
            };
            sb.Append(C($"{Rel(f.File, baseDir)}:{f.Line}:{f.Column}", "1")).Append("  ")
              .Append(C(label, code)).Append("  ")
              .Append(C(f.Rule.Id, "2")).Append("  ")
              .AppendLine(f.Message);
        }

        if (findings.Count > 0)
        {
            sb.AppendLine();
            foreach (var rule in findings.Select(f => f.Rule).Distinct().OrderBy(r => r.Id))
                sb.Append(C($"{rule.Id} {rule.Title}", "1")).AppendLine().Append("  ").AppendLine(rule.Help);
            sb.AppendLine();
        }

        int e = findings.Count(f => f.Rule.Severity == Severity.Error);
        int w = findings.Count(f => f.Rule.Severity == Severity.Warning);
        int i = findings.Count(f => f.Rule.Severity == Severity.Info);
        string summary = findings.Count == 0
            ? $"No DPI problems found in {files} files (target {target})."
            : $"{e} error(s), {w} warning(s), {i} info in {files} files (target {target}).";
        sb.AppendLine(C(summary, findings.Count == 0 ? "32" : e > 0 ? "31" : "33"));
        return sb.ToString();
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string Json(List<Finding> findings, string baseDir, Target target) =>
        JsonSerializer.Serialize(new
        {
            target = target.ToString(),
            findings = findings.Select(f => new
            {
                rule = f.Rule.Id,
                severity = f.Rule.Severity.ToString().ToLowerInvariant(),
                file = Rel(f.File, baseDir),
                line = f.Line,
                column = f.Column,
                message = f.Message,
            }),
        }, JsonOptions) + Environment.NewLine;

    /// <summary>Workflow commands: GitHub Actions shows them as annotations on the changed lines.</summary>
    public static string GitHub(List<Finding> findings, string baseDir) =>
        string.Concat(findings.Select(f =>
        {
            string level = f.Rule.Severity == Severity.Info ? "notice" : f.Rule.Severity.ToString().ToLowerInvariant();
            string file = Escape(Rel(f.File, baseDir)).Replace(":", "%3A").Replace(",", "%2C");
            return $"::{level} file={file},line={f.Line},col={f.Column},title={f.Rule.Id}::{Escape(f.Message)}{Environment.NewLine}";
        }));

    private static string Escape(string text) => text.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");

    /// <summary>SARIF 2.1.0, for GitHub code scanning and other viewers.</summary>
    public static string Sarif(List<Finding> findings, string baseDir) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = "dpi-lint",
                            version = Program.Version,
                            informationUri = "https://github.com/furkiak/dpi-lint",
                            rules = Rules.All.Select(r => new
                            {
                                id = r.Id,
                                name = r.Title,
                                shortDescription = new { text = r.Title },
                                fullDescription = new { text = r.Help },
                                helpUri = $"https://github.com/furkiak/dpi-lint#{r.Id.ToLowerInvariant()}",
                                defaultConfiguration = new { level = Level(r.Severity) },
                            }),
                        },
                    },
                    results = findings.Select(f => new
                    {
                        ruleId = f.Rule.Id,
                        level = Level(f.Rule.Severity),
                        message = new { text = f.Message },
                        locations = new[]
                        {
                            new
                            {
                                physicalLocation = new
                                {
                                    artifactLocation = new { uri = string.Join('/', Rel(f.File, baseDir).Split('/').Select(Uri.EscapeDataString)) },
                                    region = new { startLine = f.Line, startColumn = f.Column },
                                },
                            },
                        },
                    }),
                },
            },
        }, JsonOptions) + Environment.NewLine;

    private static string Level(Severity s) => s switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        _ => "note",
    };
}
