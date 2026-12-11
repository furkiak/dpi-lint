using Xunit;

namespace DpiLint.Tests;

public sealed class ScannerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dpi-lint-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private List<Finding> Scan(Target? target = null) => new Scanner(target ?? Target.Default).Scan(_dir);

    private static string[] Ids(IEnumerable<Finding> findings) => findings.Select(f => f.Rule.Id).ToArray();

    private const string WpfExe = """
        <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>WinExe</OutputType>
        <TargetFramework>net8.0-windows</TargetFramework><UseWPF>true</UseWPF></PropertyGroup></Project>
        """;

    private static string Window(string attrs) =>
        $"""<Window x:Class="A.B" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" {attrs}><Grid/></Window>""";

    [Fact]
    public void Samples_report_every_planted_problem()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples");
        var ids = Ids(new Scanner(Target.Default).Scan(root));
        Assert.Equal(
            ["DPI001", "DPI002", "DPI010", "DPI011", "DPI011", "DPI020", "DPI030", "DPI031", "DPI033", "DPI041", "DPI061"],
            ids.Order().ToArray());
    }

    [Fact]
    public void Min_size_is_checked_against_the_target_work_area()
    {
        Write("App/App.csproj", WpfExe);
        Write("App/Main.xaml", Window("""MinWidth="700" MinHeight="540" """));

        var at200 = Scan(Target.Parse("1920x1080@200%"));
        var finding = Assert.Single(at200);
        Assert.Equal("DPI010", finding.Rule.Id);
        Assert.Equal(1, finding.Line);

        Assert.Empty(Scan(Target.Parse("1920x1080@150%"))); // 1280 x 672 DIP
    }

    [Fact]
    public void Derived_windows_and_user_controls()
    {
        Write("App/App.csproj", WpfExe);
        Write("App/Glass.xaml", Window("").Replace("<Window", "<controls:GlassWindow").Replace("</Window>", "</controls:GlassWindow>")
            .Replace("<Grid/>", "").Replace("x:Class", "MinHeight=\"900\" x:Class"));
        Write("App/Panel.xaml", """<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" MinHeight="900"/>""");

        var finding = Assert.Single(Scan());
        Assert.EndsWith("Glass.xaml", finding.File);
    }

    [Fact]
    public void Default_size_is_fine_when_the_code_clamps_to_the_work_area()
    {
        Write("App/App.csproj", WpfExe);
        Write("App/Main.xaml", Window("""Width="1400" Height="900" """));
        Assert.Equal(["DPI011", "DPI011"], Ids(Scan()));

        Write("App/Main.xaml.cs", "class M { void F() { Width = System.Math.Min(Width, System.Windows.SystemParameters.WorkArea.Width); } }");
        Assert.Empty(Scan());
    }

    [Fact]
    public void Glass_frame_is_fine_once_WS_SYSMENU_is_removed()
    {
        Write("App/App.csproj", WpfExe);
        Write("App/Glass.cs", "class G { void F() { var c = new WindowChrome { GlassFrameThickness = new Thickness(-1) }; } }");
        Assert.Equal(["DPI020"], Ids(Scan()));

        Write("App/Native.cs", "static class N { const int WS_SYSMENU = 0x00080000; }");
        Assert.Empty(Scan());
    }

    [Fact]
    public void Comments_and_suppressions_are_respected()
    {
        Write("App/App.csproj", WpfExe);
        Write("App/A.cs", """
            class A
            {
                // double s = dpi / 96;
                /* double t = 96 * x; */
                double U(double x) => x / 96.0; // dpi-lint-disable-line DPI033
                // dpi-lint-disable DPI033
                double V(double x) => x * 96;
                double W(double x) => x / 96d;
                string S = "1/96";
            }
            """);
        var finding = Assert.Single(Scan());
        Assert.Equal(("DPI033", 8), (finding.Rule.Id, finding.Line));
    }

    [Fact]
    public void Winforms_per_monitor_settings_are_recognized()
    {
        const string Proj = """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>WinExe</OutputType>
            <TargetFramework>net8.0-windows</TargetFramework><UseWindowsForms>true</UseWindowsForms>{0}</PropertyGroup></Project>
            """;
        Write("F/F.csproj", string.Format(Proj, ""));
        Assert.Equal(["DPI001"], Ids(Scan()));

        Write("F/F.csproj", string.Format(Proj, "<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>"));
        Assert.Empty(Scan());

        Write("F/F.csproj", string.Format(Proj, ""));
        Write("F/Program.cs", "static class P { static void Main() { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } }");
        Assert.Empty(Scan());
    }

    [Fact]
    public void Manifest_variants()
    {
        Write("App/App.csproj", WpfExe.Replace("net8.0-windows", "net48"));
        Assert.Equal(["DPI004"], Ids(Scan()));

        Write("App/app.manifest", "<dpiAwareness>PerMonitorV2, PerMonitor</dpiAwareness><dpiAware>true</dpiAware>");
        Assert.Empty(Scan());

        Write("App/app.manifest", "<dpiAware>true/pm</dpiAware>");
        Assert.Empty(Scan());

        Write("App/app.manifest", "<!-- <dpiAwareness>PerMonitorV2</dpiAwareness> --><dpiAware>false</dpiAware>");
        Assert.Equal(["DPI003"], Ids(Scan()));
    }

    [Fact]
    public void Hosted_extensions_and_libraries_skip_process_awareness()
    {
        Write("Ext/Ext.csproj", """
            <Project><PropertyGroup><OutputType>Library</OutputType><UseWPF>true</UseWPF><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup>
            <ItemGroup><PackageReference Include="Microsoft.VSSDK.BuildTools" Version="17.0" /></ItemGroup></Project>
            """);
        Assert.Empty(Scan());
    }

    [Fact]
    public void Pinvoke_declarations_are_not_calls()
    {
        Write("App/App.csproj", WpfExe);
        Write("App/N.cs", """
            static class N
            {
                [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
                static void F() { GetCursorPos(out var p); int d = GetDeviceCaps(GetDC(IntPtr.Zero), 88); }
            }
            """);
        Assert.Equal(["DPI031", "DPI061"], Ids(Scan()).Order().ToArray());
    }

    [Theory]
    [InlineData("1920x1080@200%", 960, 492)]
    [InlineData("3840x2400@250", 1536, 912)]
    public void Target_parsing(string text, double width, double height)
    {
        var t = Target.Parse(text);
        Assert.Equal(width, t.LogicalWidth);
        Assert.Equal(height, t.LogicalHeight);
    }

    [Fact]
    public void Cli_formats_and_exit_codes()
    {
        Write("App/App.csproj", WpfExe);
        Write("App/Main.xaml", Window("""MinHeight="900" """));

        var text = new StringWriter();
        Assert.Equal(1, Program.Run([_dir], text));
        Assert.Contains("DPI010", text.ToString());

        Assert.Equal(0, Program.Run([_dir, "--fail-on", "none"], TextWriter.Null));
        Assert.Equal(0, Program.Run([_dir, "--ignore", "DPI010"], TextWriter.Null));

        var sarif = new StringWriter();
        Program.Run([_dir, "-f", "sarif"], sarif);
        using var doc = System.Text.Json.JsonDocument.Parse(sarif.ToString());
        var result = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0];
        Assert.Equal("DPI010", result.GetProperty("ruleId").GetString());
        Assert.Equal("App/Main.xaml", result.GetProperty("locations")[0].GetProperty("physicalLocation")
            .GetProperty("artifactLocation").GetProperty("uri").GetString());
    }
}
