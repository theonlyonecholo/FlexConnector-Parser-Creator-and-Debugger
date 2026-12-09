using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace ParserDesigner.CrossPlatform;

internal enum ThemeChoice
{
    Light, Dark, System
}
internal enum DensityChoice
{
    Comfortable, Compact
}
internal sealed record AppearanceSettings(ThemeChoice Theme = ThemeChoice.Light, DensityChoice Density = DensityChoice.Comfortable);

/// <summary>
/// Light/dark colors as theme resources and comfortable/compact control sizes as swappable styles.
/// Controls bind to the resource keys below, so a change applies to open windows immediately.
/// </summary>
internal static class Appearance
{
    public const string WindowBackground = "PdWindowBackground";
    public const string EditorBackground = "PdEditorBackground";
    public const string EditorForeground = "PdEditorForeground";
    public const string EditorBorder = "PdEditorBorder";
    public const string CardBackground = "PdCardBackground";
    public const string HeaderBackground = "PdHeaderBackground";
    public const string HeaderSubtle = "PdHeaderSubtle";
    public const string Splitter = "PdSplitter";
    public const string GroupBorder = "PdGroupBorder";
    public const string MutedText = "PdMutedText";
    public const string NeutralText = "PdNeutralText";
    public const string ErrorText = "PdErrorText";
    public const string WarningText = "PdWarningText";
    public const string OkText = "PdOkText";
    public const string IconStroke = "PdIconStroke";
    public const string SectionText = "PdSectionText";

    // Text on capture highlights stays dark: the pastel backgrounds are the same in both themes.
    public static readonly IBrush HighlightText = Brush.Parse("#111827");

    private static readonly (string Key, string Light, string Dark)[] Palette =
    [
        (WindowBackground, "#eef2f7", "#161b24"),
        (EditorBackground, "#ffffff", "#0f141b"),
        (EditorForeground, "#000000", "#e6edf3"),
        (EditorBorder, "#9aa8ba", "#3d4b5f"),
        (CardBackground, "#ffffff", "#1f2733"),
        (HeaderBackground, "#142238", "#0b1320"),
        (HeaderSubtle, "#bcd0e8", "#9fb3cc"),
        (Splitter, "#dde5ef", "#2a3443"),
        (GroupBorder, "#c9d4e2", "#344154"),
        (MutedText, "#4a5a70", "#a3b3c6"),
        (NeutralText, "#1e293b", "#e2e8f0"),
        (ErrorText, "#b42318", "#ff8a80"),
        (WarningText, "#8a4b00", "#ffc46b"),
        (OkText, "#166534", "#86d993"),
        (IconStroke, "#315d84", "#8ab8e6"),
        (SectionText, "#4a5a70", "#93a7bf")
    ];

    private static Styles? activeDensity;
    public static AppearanceSettings Current { get; private set; } = new();
    public static string SettingsPath { get; set; } = Ui.LocalDataPath("appearance.properties");

    /// <summary>Registers the light and dark dictionaries once, at application start.</summary>
    public static void Install(Application app)
    {
        var light = new ResourceDictionary();
        var dark = new ResourceDictionary();
        foreach (var (key, lightColor, darkColor) in Palette)
        {
            light[key] = new SolidColorBrush(Color.Parse(lightColor));
            dark[key] = new SolidColorBrush(Color.Parse(darkColor));
        }
        app.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
        app.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;
        Apply(app, Load(SettingsPath));
    }

    public static void Apply(Application app, AppearanceSettings settings)
    {
        app.RequestedThemeVariant = settings.Theme switch
        {
            ThemeChoice.Dark => ThemeVariant.Dark,
            ThemeChoice.System => ThemeVariant.Default,
            _ => ThemeVariant.Light
        };
        if (activeDensity is not null)
            app.Styles.Remove(activeDensity);
        activeDensity = DensityStyles(settings.Density);
        app.Styles.Add(activeDensity);
        Current = settings;
    }

    /// <summary>Applies and stores the choice; a storage failure leaves the change active for this session.</summary>
    public static string? Change(Application app, AppearanceSettings settings)
    {
        Apply(app, settings);
        try
        {
            Save(SettingsPath, settings);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Appearance applied, but it could not be saved: " + ex.Message;
        }
    }

    public static void Use(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        if (target is Control control)
            control.Bind(property, control.GetResourceObservable(key));
    }

    public static IDisposable Track(Control control, AvaloniaProperty property, string key) =>
        control.Bind(property, control.GetResourceObservable(key));

    internal static AppearanceSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 4096)
                return new();
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    internal static AppearanceSettings Parse(string text)
    {
        var settings = new AppearanceSettings();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int equals = line.IndexOf('=');
            if (equals <= 0)
                continue;
            string key = line[..equals].Trim(), value = line[(equals + 1)..].Trim();
            if (key == "theme" && Enum.TryParse(value, true, out ThemeChoice theme) && Enum.IsDefined(theme))
                settings = settings with
                {
                    Theme = theme
                };
            else if (key == "density" && Enum.TryParse(value, true, out DensityChoice density) && Enum.IsDefined(density))
                settings = settings with
                {
                    Density = density
                };
        }
        return settings;
    }

    internal static void Save(string path, AppearanceSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, $"theme={settings.Theme}\ndensity={settings.Density}\n");
        File.Move(temp, path, true);
    }

    private static Styles DensityStyles(DensityChoice density)
    {
        // Comfortable keeps the original sizes; compact tightens controls, list rows and tabs.
        if (density == DensityChoice.Comfortable)
            return
            [
                MakeStyle(s => s.OfType<Button>().Class("action"), (Layoutable.MinHeightProperty, 34d)),
                MakeStyle(s => s.OfType<TextBox>().Class("field"), (Layoutable.MinHeightProperty, 34d), (TemplatedControl.PaddingProperty, new Thickness(8, 5))),
                MakeStyle(s => s.OfType<ComboBox>(), (Layoutable.MinHeightProperty, 34d))
            ];
        return
        [
            MakeStyle(s => s.OfType<Button>().Class("action"), (Layoutable.MinHeightProperty, 27d), (TemplatedControl.PaddingProperty, new Thickness(7, 2))),
            MakeStyle(s => s.OfType<TextBox>().Class("field"), (Layoutable.MinHeightProperty, 27d), (TemplatedControl.PaddingProperty, new Thickness(6, 2))),
            MakeStyle(s => s.OfType<ComboBox>(), (Layoutable.MinHeightProperty, 27d), (TemplatedControl.PaddingProperty, new Thickness(8, 2, 0, 2))),
            MakeStyle(s => s.OfType<ListBoxItem>(), (TemplatedControl.PaddingProperty, new Thickness(8, 3))),
            MakeStyle(s => s.OfType<TabItem>(), (Layoutable.MinHeightProperty, 32d), (TemplatedControl.PaddingProperty, new Thickness(10, 0)))
        ];
    }

    private static Style MakeStyle(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object Value)[] setters)
    {
        var style = new Style(selector);
        foreach (var (property, value) in setters)
            style.Setters.Add(new Setter(property, value));
        return style;
    }
}
