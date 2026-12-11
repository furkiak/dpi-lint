using System.Text.RegularExpressions;

namespace DpiLint;

/// <summary>A .csproj / .vbproj and what kind of UI app it is.</summary>
internal sealed class Project
{
    public required string Path { get; init; }
    public required string Directory { get; init; }
    public required string Text { get; init; }
    public bool IsWpf { get; init; }
    public bool IsWinForms { get; init; }
    public bool IsExe { get; init; }
    public bool IsNetFramework { get; init; }

    /// <summary>A Visual Studio extension (or other plug-in) runs inside its host's process, which owns DPI awareness.</summary>
    public bool IsHosted { get; init; }

    public List<string> Files { get; } = [];
}

public sealed class Scanner
{
    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", ".git", ".vs", "node_modules", "packages", "TestResults", "artifacts" };

    private static readonly Regex Suppress = new(@"dpi-lint-disable(?:-line)?(?<ids>(?:\s+DPI\d{3})*)", RegexOptions.Compiled);

    private readonly Target _target;
    private readonly HashSet<string> _ignored;

    public Scanner(Target target, IEnumerable<string>? ignoredRules = null)
    {
        _target = target;
        _ignored = new HashSet<string>(ignoredRules ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public int FilesScanned { get; private set; }

    public List<Finding> Scan(string root)
    {
        root = System.IO.Path.GetFullPath(root);
        var files = File.Exists(root) ? [root] : Walk(root).ToList();
        var projects = files.Where(IsProjectFile).Select(LoadProject).OrderByDescending(p => p.Directory.Length).ToList();
        var loose = new List<string>();

        foreach (var file in files.Where(f => !IsProjectFile(f)))
        {
            var owner = projects.FirstOrDefault(p => file.StartsWith(p.Directory + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            (owner?.Files ?? loose).Add(file);
        }

        var findings = new List<Finding>();
        foreach (var project in projects)
            ScanProject(project, findings);

        // Files outside any project (a single .xaml passed on the command line, for example).
        var unknown = new Project
        {
            Path = "", Directory = root, Text = "",
            IsWpf = loose.Any(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)),
        };
        unknown.Files.AddRange(loose);
        ScanSources(unknown, findings);

        return findings
            .Where(f => !_ignored.Contains(f.Rule.Id))
            .OrderBy(f => f.File, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Line).ThenBy(f => f.Column)
            .ToList();
    }

    private static IEnumerable<string> Walk(string dir)
    {
        IEnumerable<string> entries;
        try
        {
            entries = System.IO.Directory.EnumerateFileSystemEntries(dir).ToList();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            yield break;
        }

        foreach (var entry in entries)
        {
            if (System.IO.Directory.Exists(entry))
            {
                if (SkippedDirs.Contains(System.IO.Path.GetFileName(entry)))
                    continue;
                foreach (var f in Walk(entry))
                    yield return f;
            }
            else if (IsInteresting(entry))
            {
                yield return entry;
            }
        }
    }

    private static bool IsInteresting(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext is ".cs" or ".vb" or ".xaml" or ".manifest" or ".csproj" or ".vbproj" or ".config";
    }

    private static bool IsProjectFile(string path) =>
        path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);

    private static Project LoadProject(string path)
    {
        var text = SafeRead(path);
        bool Has(string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase);
        return new Project
        {
            Path = path,
            Directory = System.IO.Path.GetDirectoryName(path)!,
            Text = text,
            IsWpf = Has(@"<UseWPF>\s*true") || Has(@"Include=""PresentationFramework"),
            IsWinForms = Has(@"<UseWindowsForms>\s*true") || Has(@"Include=""System\.Windows\.Forms"""),
            IsExe = Has(@"<OutputType>\s*WinExe") || Has(@"<OutputType>\s*Exe"),
            IsNetFramework = Has(@"<TargetFrameworkVersion>\s*v4") || Has(@"<TargetFrameworks?>[^<]*\bnet4\d"),
            IsHosted = Has("Microsoft.VSSDK.BuildTools") || Has(@"\.vsixmanifest") || Has("<GeneratePkgDefFile>"),
        };
    }

    private static string SafeRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // Project level ==================================================================================================

    private void ScanProject(Project project, List<Finding> findings)
    {
        if ((project.IsWpf || project.IsWinForms) && project.IsExe && !project.IsHosted)
            CheckProcessAwareness(project, findings);
        ScanSources(project, findings);
    }

    private static readonly Regex PerMonitorV2 = new(@"PerMonitorV2", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private void CheckProcessAwareness(Project project, List<Finding> findings)
    {
        var manifests = project.Files.Where(f => f.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)).ToList();
        bool perMonitor = false;

        foreach (var manifest in manifests)
        {
            var text = StripXmlComments(SafeRead(manifest));
            var awareness = Regex.Match(text, @"<(?:\w+:)?dpiAwareness[^>]*>\s*([^<]*)<", RegexOptions.IgnoreCase);
            var aware = Regex.Match(text, @"<(?:\w+:)?dpiAware[^>]*>\s*([^<]*)<", RegexOptions.IgnoreCase);

            if (awareness.Success && awareness.Groups[1].Value.Contains("PerMonitor", StringComparison.OrdinalIgnoreCase))
            {
                perMonitor = true;
                continue;
            }
            if (awareness.Success && awareness.Groups[1].Value.Trim().Equals("unaware", StringComparison.OrdinalIgnoreCase))
            {
                Add(findings, Rules.ManifestUnaware, manifest, SafeRead(manifest), awareness.Index, "dpiAwareness is 'unaware'.");
                perMonitor = true; // reported; don't also report DPI001/DPI004
                continue;
            }
            if (aware.Success)
            {
                var value = aware.Groups[1].Value.Trim();
                if (value.Contains("pm", StringComparison.OrdinalIgnoreCase) || value.Contains("per monitor", StringComparison.OrdinalIgnoreCase))
                {
                    perMonitor = true;
                }
                else if (value.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    Add(findings, Rules.ManifestUnaware, manifest, SafeRead(manifest), aware.Index, "dpiAware is 'false'.");
                    perMonitor = true;
                }
                else
                {
                    Add(findings, Rules.ManifestSystemAware, manifest, SafeRead(manifest), aware.Index,
                        $"<dpiAware>{value}</dpiAware> without a per-monitor <dpiAwareness>: blurry on secondary monitors.");
                    perMonitor = true;
                }
            }
        }

        if (perMonitor)
            return;

        if (project.IsWinForms)
        {
            bool configured = PerMonitorV2.IsMatch(Regex.Match(project.Text, @"<ApplicationHighDpiMode>[^<]*<").Value)
                || project.Files.Any(f => (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
                                          && Regex.IsMatch(SafeRead(f), @"SetHighDpiMode\s*\(\s*(System\.Windows\.Forms\.)?HighDpiMode\.PerMonitorV2"))
                || project.Files.Any(f => f.EndsWith(".config", StringComparison.OrdinalIgnoreCase)
                                          && Regex.IsMatch(SafeRead(f), @"DpiAwareness""\s+value=""PerMonitorV2", RegexOptions.IgnoreCase));
            if (!configured)
                Add(findings, Rules.WinFormsNotPerMonitor, project.Path, project.Text, 0,
                    "No PerMonitorV2 setting found (project, Application.SetHighDpiMode, app.config or app.manifest).");
        }
        else if (project.IsWpf && project.IsNetFramework)
        {
            Add(findings, Rules.WpfFrameworkNotPerMonitor, project.Path, project.Text, 0,
                manifests.Count == 0 ? "The project has no app.manifest." : "app.manifest has no per-monitor <dpiAwareness>.");
        }
    }

    private static string StripXmlComments(string text) =>
        Regex.Replace(text, "<!--.*?-->", m => new string('\n', m.Value.Count(c => c == '\n')), RegexOptions.Singleline);

    // Sources ========================================================================================================

    private static readonly Regex XamlRoot = new(@"<(?<tag>[A-Za-z_][\w.:]*)(?<attrs>(?:[^>""']|""[^""]*""|'[^']*')*)>", RegexOptions.Compiled);
    private static readonly Regex XamlSize = new(@"\b(?<name>MinWidth|MinHeight|Width|Height)\s*=\s*""(?<value>\d+(?:\.\d+)?)""", RegexOptions.Compiled);
    private static readonly Regex XamlGlassFrame = new(@"GlassFrameThickness\s*=\s*""\s*-1\s*""", RegexOptions.Compiled);
    private static readonly Regex CsGlassFrame = new(@"GlassFrameThickness\s*=[^;]*Thickness\s*\(\s*-1\s*\)", RegexOptions.Compiled);
    private static readonly Regex CaptionMitigation = new(@"WS_SYSMENU|0x00080000|UseAeroCaptionButtons\s*=\s*true", RegexOptions.Compiled);
    private static readonly Regex FormsScreen = new(@"(?<![\w.])(?:System\.Windows\.Forms\.)?Screen\.(?:PrimaryScreen|AllScreens|FromHandle|FromPoint|FromControl|FromRectangle|GetWorkingArea|GetBounds)\b", RegexOptions.Compiled);
    private static readonly Regex DeviceCaps = new(@"GetDeviceCaps\s*\((?:[^()]|\([^()]*\))*?(?:LOGPIXELSX|LOGPIXELSY|,\s*(?:88|90)\s*\))", RegexOptions.Compiled);
    private static readonly Regex Ninety6 = new(@"(?:[*/]\s*96(?:\.0+)?[dDfFmM]?\b(?!\.\d))|(?:(?<![\w.])96(?:\.0+)?[dDfFmM]?\s*[*/])", RegexOptions.Compiled);
    private static readonly Regex AutoScaleNone = new(@"AutoScaleMode\s*=\s*(?:System\.Windows\.Forms\.)?AutoScaleMode\.None\b", RegexOptions.Compiled);
    private static readonly Regex CursorPixels = new(@"\bGetCursorPos\s*\(|(?:System\.Windows\.Forms\.)?Cursor\.Position\b|(?<![\w.])Control\.MousePosition\b", RegexOptions.Compiled);

    private void ScanSources(Project project, List<Finding> findings)
    {
        var sources = project.Files
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f, SafeRead);
        var xamls = project.Files.Where(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)).ToDictionary(f => f, SafeRead);
        FilesScanned += sources.Count + xamls.Count;

        bool clampsToWorkArea = sources.Values.Any(t => t.Contains("WorkArea", StringComparison.Ordinal));
        bool mitigatesCaption = sources.Values.Any(t => CaptionMitigation.IsMatch(t));
        bool wpf = project.IsWpf || xamls.Count > 0;

        foreach (var (file, text) in xamls)
        {
            CheckXamlWindow(file, text, clampsToWorkArea, findings);
            if (!mitigatesCaption)
                foreach (Match m in XamlGlassFrame.Matches(text))
                    Add(findings, Rules.GlassFrameCaptionButtons, file, text, m.Index,
                        "GlassFrameThickness=\"-1\" and WS_SYSMENU is never removed: Windows' caption buttons can show through the title bar.");
        }

        foreach (var (file, text) in sources)
        {
            var code = StripComments(text);
            bool designer = file.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".Designer.vb", StringComparison.OrdinalIgnoreCase);

            if (!mitigatesCaption)
                foreach (Match m in CsGlassFrame.Matches(code))
                    Add(findings, Rules.GlassFrameCaptionButtons, file, text, m.Index,
                        "GlassFrameThickness is set to -1 and WS_SYSMENU is never removed: Windows' caption buttons can show through the title bar.");

            if (wpf && !project.IsWinForms)
            {
                foreach (Match m in FormsScreen.Matches(code))
                    Add(findings, Rules.WinFormsScreenInWpf, file, text, m.Index,
                        $"{m.Value} is in physical pixels; WPF coordinates are DIPs.");
                foreach (Match m in CursorPixels.Matches(code))
                    if (!IsDeclaration(code, m.Index))
                        Add(findings, Rules.CursorPixelsInWpf, file, text, m.Index,
                            $"{m.Value.TrimEnd('(', ' ')} returns physical pixels; WPF coordinates are DIPs.");
            }

            foreach (Match m in DeviceCaps.Matches(code))
                Add(findings, Rules.SystemDpiQuery, file, text, m.Index, "GetDeviceCaps(LOGPIXELSX/Y) returns the system DPI, not the window's monitor DPI.");

            if (!designer)
                foreach (Match m in Ninety6.Matches(code))
                    Add(findings, Rules.Hardcoded96, file, text, m.Index, "Scales by a fixed 96 DPI.");

            foreach (Match m in AutoScaleNone.Matches(code))
                Add(findings, Rules.AutoScaleNone, file, text, m.Index, "AutoScaleMode.None: the form will not scale with DPI.");
        }
    }

    private void CheckXamlWindow(string file, string text, bool clampsToWorkArea, List<Finding> findings)
    {
        var body = StripXmlComments(Regex.Replace(text, @"<\?.*?\?>", m => new string(' ', m.Length), RegexOptions.Singleline));
        var root = XamlRoot.Match(body);
        if (!root.Success)
            return;
        var tag = root.Groups["tag"].Value;
        var local = tag[(tag.LastIndexOf(':') + 1)..];
        if (!local.EndsWith("Window", StringComparison.Ordinal))
            return;

        var attrs = root.Groups["attrs"];
        double lw = _target.LogicalWidth, lh = _target.LogicalHeight;

        foreach (Match m in XamlSize.Matches(attrs.Value))
        {
            var name = m.Groups["name"].Value;
            var value = double.Parse(m.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture);
            bool horizontal = name.EndsWith("Width", StringComparison.Ordinal);
            double limit = horizontal ? lw : lh;
            if (value <= limit)
                continue;

            int index = attrs.Index + m.Index;
            string area = horizontal ? $"{lw:0} DIP wide" : $"{lh:0} DIP tall (taskbar excluded)";
            if (name.StartsWith("Min", StringComparison.Ordinal))
                Add(findings, Rules.MinSizeTooLarge, file, text, index,
                    $"{name}=\"{m.Groups["value"].Value}\" but the screen at {_target} is only {area}: the window cannot fit.");
            else if (!clampsToWorkArea)
                Add(findings, Rules.SizeTooLarge, file, text, index,
                    $"{name}=\"{m.Groups["value"].Value}\" but the screen at {_target} is only {area}.");
        }
    }

    /// <summary>True for a P/Invoke declaration ("static extern bool GetCursorPos(...)") rather than a call.</summary>
    private static bool IsDeclaration(string code, int index)
    {
        int lineStart = code.LastIndexOf('\n', Math.Max(index - 1, 0)) + 1;
        return code.AsSpan(lineStart, index - lineStart).Contains("extern ", StringComparison.Ordinal);
    }

    /// <summary>Blanks comments and string contents and keeps offsets, so line numbers stay right.</summary>
    internal static string StripComments(string code)
    {
        var chars = code.ToCharArray();
        int i = 0;
        while (i < chars.Length)
        {
            char c = chars[i];
            if (c == '"' || c == '\'')
            {
                // Skip string and char literals (verbatim strings: "" escapes).
                // Their contents are blanked too: "1/96" in a string is not DPI math.
                bool verbatim = i > 0 && chars[i - 1] == '@';
                i++;
                while (i < chars.Length && chars[i] != c && chars[i] != '\n')
                {
                    if (!verbatim && chars[i] == '\\' && i + 1 < chars.Length && chars[i + 1] != '\n')
                        chars[i++] = ' ';
                    else if (verbatim && chars[i] == c && i + 1 < chars.Length && chars[i + 1] == c)
                        chars[i++] = ' ';
                    chars[i++] = ' ';
                }
                i++;
            }
            else if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '/')
            {
                while (i < chars.Length && chars[i] != '\n')
                    chars[i++] = ' ';
            }
            else if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '*')
            {
                while (i < chars.Length && !(chars[i] == '*' && i + 1 < chars.Length && chars[i + 1] == '/'))
                {
                    if (chars[i] != '\n')
                        chars[i] = ' ';
                    i++;
                }
                if (i < chars.Length)
                {
                    chars[i++] = ' ';
                    chars[i++] = ' ';
                }
            }
            else
            {
                i++;
            }
        }
        return new string(chars);
    }

    private static void Add(List<Finding> findings, Rule rule, string file, string text, int index, string message)
    {
        int line = 1, lineStart = 0;
        for (int i = 0; i < index && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        // Inline suppression: "dpi-lint-disable-line [DPI010 ...]" on the line itself, or "dpi-lint-disable" on the line above.
        if (IsSuppressed(rule, LineAt(text, lineStart)) || (lineStart > 0 && IsSuppressed(rule, LineAt(text, PreviousLineStart(text, lineStart)), aboveOnly: true)))
            return;

        findings.Add(new Finding(rule, file, line, index - lineStart + 1, message));
    }

    private static string LineAt(string text, int start)
    {
        int end = text.IndexOf('\n', start);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static int PreviousLineStart(string text, int lineStart)
    {
        int i = lineStart - 2;
        while (i >= 0 && text[i] != '\n')
            i--;
        return i + 1;
    }

    private static bool IsSuppressed(Rule rule, string line, bool aboveOnly = false)
    {
        var m = Suppress.Match(line);
        if (!m.Success || (aboveOnly && m.Value.Contains("-line", StringComparison.Ordinal)))
            return false;
        var ids = m.Groups["ids"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return ids.Length == 0 || ids.Contains(rule.Id, StringComparer.OrdinalIgnoreCase);
    }
}
