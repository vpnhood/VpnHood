using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppUi.Avalonia.Classic.Styles;

// The look: one theme per look - the same keys, two sets of values. Blue is the default and violet is merged over it, both
// by LoadLook, before the App loads the XAML whose styles read the keys - a dictionary merged later wins, a dictionary
// merged after the styles wins nothing.
//
// A product may bring a look of its own in its store, themes/<theme>/manifest.json: one of these two, which "basedOn"
// names, drawn in the colours that "tones" gives in place of its own, by their names in Colors.axaml, and laid out as "home",
// "settings" and "menu" name it, each by the names of its kind; as this UI's own looks are without them.
public static class AppTheme
{
    private const string Blue = "blue";
    private const string Violet = "violet";

    // the colours the product's look draws with, by their names; none for a look of this UI
    private static IReadOnlyDictionary<string, Color> _tones = new Dictionary<string, Color>();

    // the look of this UI that is drawn: the app's own, or the one the product's look is based on
    public static string BaseName { get; private set; } = Blue;

    // how the look lays the app out: read as a view is made, as its colours are
    public static HomeKind Home { get; private set; }
    public static SettingsKind Settings { get; private set; }
    public static MenuKind Menu { get; private set; }

    // Reads the app's look out of the store where it is the product's own, before the look is loaded. One that can't be read
    // is a build bug: it is logged, as its colours for the system's chrome are (ThemeColors), and the app is drawn in blue.
    public static async Task PrepareAsync(IAssetProvider assets, string? uiTheme, CancellationToken cancellationToken)
    {
        BaseName = uiTheme == Violet ? Violet : Blue;
        Home = HomeKind.Classic;
        Settings = SettingsKind.Rows;
        Menu = MenuKind.Drawer;
        _tones = new Dictionary<string, Color>();
        if (uiTheme is null or Blue or Violet)
            return;

        try {
            await ReadOwnLook(assets, uiTheme, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not read the product's own look from the UI's store. Theme: {Theme}", uiTheme);
        }
    }

    // The theme to merge over the default for the look; null when the default is its own. The
    // dictionary is constructed, never named by Uri: a Uri is a string to the trimmer, which drops
    // what no code reaches - and the browser bundle is trimmed to the full extent.
    public static ResourceDictionary? CreateOverride()
    {
        if (_tones.Count == 0)
            return BaseName == Violet ? new VioletTheme() : null;

        return Recolor(BaseName == Violet ? new VioletTheme() : new BlueTheme(), _tones);
    }

    private static async Task ReadOwnLook(IAssetProvider assets, string theme, CancellationToken cancellationToken)
    {
        await using var stream = await assets.TryOpenReadAsync($"themes/{theme}/manifest.json", cancellationToken).ConfigureAwait(false)
                                 ?? throw new InvalidOperationException($"The UI's store has no '{theme}' theme.");

        using var manifest = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var baseName = manifest.RootElement.GetProperty("basedOn").GetString();
        if (baseName is not (Blue or Violet))
            throw new InvalidOperationException($"The theme is based on '{baseName}', which is no look of this UI.");

        var tones = manifest.RootElement.GetProperty("tones").EnumerateObject()
            .ToDictionary(x => x.Name, x => Color.Parse(x.Value.GetString() ?? ""));

        var home = ReadKind(manifest.RootElement, "home", HomeKind.Classic);
        var settings = ReadKind(manifest.RootElement, "settings", SettingsKind.Rows);
        var menu = ReadKind(manifest.RootElement, "menu", MenuKind.Drawer);

        // together, once all of it was good
        BaseName = baseName;
        Home = home;
        Settings = settings;
        Menu = menu;
        _tones = tones;
    }

    // a name of ours as JSON writes one, "bottom" say; a number is none, though an enum would take it
    private static T ReadKind<T>(JsonElement manifest, string property, T defaultValue) where T : struct, Enum
    {
        if (!manifest.TryGetProperty(property, out var value))
            return defaultValue;

        var name = value.GetString() ?? "";
        return Enum.GetNames<T>().Contains(name, StringComparer.OrdinalIgnoreCase)
            ? Enum.Parse<T>(name, ignoreCase: true)
            : throw new InvalidOperationException($"The theme's {property} is '{name}', which this UI doesn't have.");
    }

    // The theme's keys with their brushes made anew: a colour that is a tone of the theme's, at whatever opacity, becomes the
    // product's of that name, and any other stays.
    private static ResourceDictionary Recolor(ResourceDictionary theme, IReadOnlyDictionary<string, Color> tones)
    {
        var replacements = new Dictionary<uint, Color>();
        foreach (var (name, color) in tones) {
            if (theme.TryGetResource(name, theme: null, out var value) && value is Color tone)
                replacements[WithoutOpacity(tone)] = color;
            else
                VhLogger.Instance.LogError("The look has no tone of this name, which the product's look gives. Tone: {Tone}", name);
        }

        var result = new ResourceDictionary();
        foreach (var key in GetKeys(theme)) {
            if (theme.TryGetResource(key, theme: null, out var value) && Recolor(value, replacements) is { } brush)
                result[key] = brush;
        }

        return result;
    }

    private static IBrush? Recolor(object? value, IReadOnlyDictionary<uint, Color> replacements)
    {
        return value switch {
            ISolidColorBrush brush => new ImmutableSolidColorBrush(Replace(brush.Color, replacements), brush.Opacity),
            ILinearGradientBrush brush => new LinearGradientBrush {
                StartPoint = brush.StartPoint,
                EndPoint = brush.EndPoint,
                GradientStops = [.. CreateStops(brush, replacements)]
            },
            _ => null
        };
    }

    private static IReadOnlyList<GradientStop> CreateStops(IGradientBrush brush, IReadOnlyDictionary<uint, Color> replacements)
    {
        return brush.GradientStops
            .Select(x => new GradientStop(Replace(x.Color, replacements), x.Offset))
            .ToArray();
    }

    private static Color Replace(Color color, IReadOnlyDictionary<uint, Color> replacements)
    {
        return replacements.TryGetValue(WithoutOpacity(color), out var replacement)
            ? new Color(color.A, replacement.R, replacement.G, replacement.B)
            : color;
    }

    private static uint WithoutOpacity(Color color)
    {
        return color.ToUInt32() & 0x00FFFFFF;
    }

    // a theme's own keys, and those of the files it is made of
    private static IReadOnlyList<object> GetKeys(IResourceDictionary theme)
    {
        var parts = theme.MergedDictionaries.Select(x => x switch {
            ResourceInclude include => include.Loaded,
            IResourceDictionary dictionary => dictionary,
            _ => throw new InvalidOperationException($"The theme holds a {x.GetType().Name}, whose keys are not known.")
        });

        return theme.Keys.Concat(parts.SelectMany(GetKeys)).Distinct().ToArray();
    }
}
