# dpi-lint

**Find high-DPI bugs in WPF and WinForms code before your users at 150–250% scale do.**

Windows laptops ship at 150%, 200%, even 250% display scale, and most desktop apps are still tested at 100%. The result: windows that can't fit on the screen, blurry text on the second monitor, buttons hidden behind the title bar. `dpi-lint` reads your projects, XAML and C# and points at the line.

```
$ dpi-lint
app.manifest:5:7  warning  DPI002  <dpiAware>true</dpiAware> without a per-monitor <dpiAwareness>: blurry on secondary monitors.
MainWindow.xaml:4:26  warning  DPI011  Width="1200" but the screen at 1920x1080 @ 200% is only 960 DIP wide.
MainWindow.xaml:4:39  warning  DPI011  Height="800" but the screen at 1920x1080 @ 200% is only 492 DIP tall (taskbar excluded).
MainWindow.xaml:4:67  error    DPI010  MinHeight="600" but the screen at 1920x1080 @ 200% is only 492 DIP tall (taskbar excluded): the window cannot fit.
MainWindow.xaml:6:41  warning  DPI020  GlassFrameThickness="-1" and WS_SYSMENU is never removed: Windows' caption buttons can show through the title bar.
MainWindow.xaml.cs:13:24  warning  DPI030  System.Windows.Forms.Screen.PrimaryScreen is in physical pixels; WPF coordinates are DIPs.
MainWindow.xaml.cs:20:13  warning  DPI061  GetCursorPos returns physical pixels; WPF coordinates are DIPs.
MainWindow.xaml.cs:21:28  info     DPI031  GetDeviceCaps(LOGPIXELSX/Y) returns the system DPI, not the window's monitor DPI.

1 error(s), 6 warning(s), 1 info in 2 files (target 1920x1080 @ 200%).
```

### A real bug it catches

A user of my Visual Studio extension reported ([#6](https://github.com/furkiak/visualStudioLocalLLMPlugin/issues/6)) that at 250% scale the window's close and minimize buttons were covered and the window could not be minimized. The cause was one line: `GlassFrameThickness = new Thickness(-1)` let Windows draw its own caption buttons through the custom title bar.

```
$ dpi-lint visualStudioLocalLLMPlugin --target 3840x2400@250%     # before the fix
LLLMPluginModern/UI/Controls/GlassWindow.cs:39:17  warning  DPI020  GlassFrameThickness is set to -1 and WS_SYSMENU is never removed: ...

$ dpi-lint visualStudioLocalLLMPlugin --target 3840x2400@250%     # after
No DPI problems found in 67 files (target 3840x2400 @ 250%).
```

## Install

```
dotnet tool install -g dpi-lint
```

Needs the .NET 8 SDK or newer, and runs on Windows, Linux and macOS (it only reads files).

## Usage

```
dpi-lint                                  # the current folder, recursively
dpi-lint src/MyApp                        # a folder or a single file
dpi-lint --target 1366x768@125%           # the screen to check window sizes against
dpi-lint --format sarif -o dpi.sarif      # SARIF for GitHub code scanning; also json and github
dpi-lint --fail-on warning                # exit code 1 on warnings too (default: errors)
dpi-lint --ignore DPI033,DPI031           # skip rules
dpi-lint --rules                          # list the rules
```

Suppress a single finding with a comment on the same line or the line above:

```csharp
float pixels = points * 96 / 72; // dpi-lint-disable-line DPI033
```
```xml
<!-- dpi-lint-disable DPI010 -->
<Window MinHeight="600" ...>
```

### GitHub Actions

```yaml
- uses: furkiak/dpi-lint@main
  with:
    path: .
    target: 1920x1080@200%
```

The findings show up as annotations on the pull request and, with `upload-sarif: true` and `security-events: write` permission, in the repository's code scanning tab.

## Rules

| Rule | Level | What it finds |
|------|-------|---------------|
| <a id="dpi001"></a>DPI001 | warning | WinForms app that is not per-monitor DPI aware (no `ApplicationHighDpiMode`, `SetHighDpiMode`, app.config or manifest setting): blurry on monitors with another scale. |
| <a id="dpi002"></a>DPI002 | warning | `<dpiAware>true</dpiAware>` without a per-monitor `<dpiAwareness>`: sharp on the primary monitor, blurry on the others. |
| <a id="dpi003"></a>DPI003 | warning | Manifest turns DPI awareness off: the app is stretched and blurry at every scale above 100%. |
| <a id="dpi004"></a>DPI004 | warning | WPF on .NET Framework with no per-monitor opt-in in app.manifest. |
| <a id="dpi010"></a>DPI010 | error | Window `MinWidth`/`MinHeight` larger than the screen at the target scale (in DIPs, taskbar excluded): the window cannot fit and its title bar or buttons get hidden. |
| <a id="dpi011"></a>DPI011 | warning | Window `Width`/`Height` larger than the screen, and nothing in the project clamps it to `SystemParameters.WorkArea`. |
| <a id="dpi020"></a>DPI020 | warning | `WindowChrome.GlassFrameThickness = -1` without removing `WS_SYSMENU`: Windows' own caption buttons can show through a custom title bar. |
| <a id="dpi030"></a>DPI030 | warning | `Bounds` / `WorkingArea` of a `System.Windows.Forms.Screen` in a WPF app, with no conversion in the same method: physical pixels mixed with DIPs. |
| <a id="dpi031"></a>DPI031 | info | `GetDeviceCaps(LOGPIXELSX/Y)`: the system DPI, not the DPI of the window's monitor. |
| <a id="dpi033"></a>DPI033 | info | WinForms: `points * 96 / 72`, pixels at a fixed 96 DPI. `dpi / 96` is the right way to get a scale and is not reported. |
| <a id="dpi041"></a>DPI041 | warning | WinForms `AutoScaleMode.None`: the form does not scale. |
| <a id="dpi061"></a>DPI061 | warning | `GetCursorPos` / `Cursor.Position` in WPF, with no conversion in the same method: physical pixels used as DIPs. |

Visual Studio extensions and other plug-ins (projects referencing the VSSDK) class libraries and test projects skip the process-level rules DPI001–DPI004, because the host process decides DPI awareness.

### Why 1920x1080 @ 200%?

WPF measures in device-independent pixels (1/96 inch). At 200% a 1080p screen is 960 x 540 DIPs, and the taskbar takes about 48 of those: a window with `MinHeight="540"` is already taller than the screen. Pass the smallest screen you support with `--target`.

## How it works

`dpi-lint` does not compile your code. It reads `.csproj`/`.vbproj`, `app.manifest`, `app.config`, `.xaml` and `.cs`/`.vb` files with targeted patterns (comments and string literals are ignored), and knows which project each file belongs to (`UseWPF` and `UseWindowsForms` may also come from `Directory.Build.props`). That keeps it fast and dependency-free, and means some findings are heuristics: suppress the ones that don't apply.

## Contributing

New rules are welcome. Each rule is a pattern in [`Scanner.cs`](src/DpiLint/Scanner.cs), a description in [`Model.cs`](src/DpiLint/Model.cs), and a test in [`tests`](tests/DpiLint.Tests). The [`samples`](samples) folder holds projects with every problem planted on purpose.

## License

MIT
