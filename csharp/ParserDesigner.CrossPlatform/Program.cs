using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Themes.Fluent;
using Avalonia.Styling;

namespace ParserDesigner.CrossPlatform;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        WslDisplayScale.Apply();
        BuildApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Bundled font collection: Selawik (metric-compatible with Segoe UI) and Cascadia Mono.</summary>
    internal const string BundledFonts = "fonts:ParserDesigner";

    // Render tooltips and dropdowns in the window overlay on X11 to avoid XWayland/WSLg popup resize artifacts.
    public static AppBuilder BuildApp() => BuildApp<DesignerApp>();

    internal static AppBuilder BuildApp<TApp>() where TApp : DesignerApp, new()
    {
        var builder = AppBuilder.Configure<TApp>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { OverlayPopups = true })
            .LogToTrace();
        // Windows keeps its native Segoe UI and Cascadia Mono/Consolas. Other platforms use the bundled
        // open-licensed equivalents so the interface looks the same instead of falling back to e.g. DejaVu.
        if (!OperatingSystem.IsWindows())
        {
            builder = builder
                .ConfigureFonts(fonts => fonts.AddFontCollection(new EmbeddedFontCollection(
                    new Uri(BundledFonts), new Uri("avares://ConnectorParserStudio.CrossPlatform/Assets/Fonts"))))
                .With(new FontManagerOptions { DefaultFamilyName = BundledFonts + "#Selawik" });
        }
        return builder;
    }
}

public class DesignerApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        // Use consistent form alignment regardless of the platform's font metrics.
        Styles.Add(new Avalonia.Styling.Style(s => s.OfType<Avalonia.Controls.ComboBox>())
        {
            Setters =
            {
                new Avalonia.Styling.Setter(Avalonia.Layout.Layoutable.VerticalAlignmentProperty, Avalonia.Layout.VerticalAlignment.Center),
                new Avalonia.Styling.Setter(Avalonia.Layout.Layoutable.HorizontalAlignmentProperty, Avalonia.Layout.HorizontalAlignment.Stretch)
            }
        });
        Styles.Add(new StyleInclude(new Uri("avares://AvaloniaEdit/")) { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
        // Light/dark resources and the comfortable/compact sizes (saved per user).
        Appearance.Install(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
