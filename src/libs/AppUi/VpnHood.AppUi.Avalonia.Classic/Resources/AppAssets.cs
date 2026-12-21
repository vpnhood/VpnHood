using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Common;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Streams;

namespace VpnHood.AppUi.Avalonia.Classic.Resources;

// The asset store as Avalonia draws it: the fonts as the collection the styles name, the images
// and the country flags as bitmaps, decoded once each. Where the files come from is the provider
// the head hands in (PrepareAsync) - a folder in process, the app's web host from a browser page -
// and this class only turns them into what a view can show. Nothing here waits: a bitmap is asked
// for asynchronously (AppImage), and the fonts are fetched before the first view.
public static class AppAssets
{
    private static IAssetProvider? _assets;
    private static IReadOnlyList<byte[]>? _fontFiles;
    private static bool _fontsRegistered;
    private static bool _isRegisterPending; // the look was loaded before the fonts were read
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Bitmaps = new();
    private static readonly Lock BitmapRetryLock = new();

    private static IAssetProvider Assets => _assets ?? throw new InvalidOperationException(
        $"The assets have not been prepared: {nameof(AppAssets)}.{nameof(PrepareAsync)} runs before the first view.");

    // The provider, and the files of the fonts out of it - every face fonts/index.json names, and in a
    // browser those of browser-fonts/ too, which an app leaves unread - which every page's text needs
    // before it is drawn. On any thread: the look registers them as it loads, on the UI's, or, where it loaded first,
    // this does, on the thread that read them, as the desktop's message window always had them.
    public static async Task PrepareAsync(IAssetProvider assets, CancellationToken cancellationToken)
    {
        _assets = assets;
        var files = new List<byte[]>();
        await ReadFonts(assets, AppFonts.IndexPath, AppFonts.FolderName, files, cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsBrowser())
            await ReadFonts(assets, AppFonts.BrowserIndexPath, AppFonts.BrowserFolderName, files, cancellationToken).ConfigureAwait(false);

        _fontFiles = files;
        if (_isRegisterPending)
            RegisterFonts();
    }

    private static async Task ReadFonts(IAssetProvider assets, string indexPath, string folderName, List<byte[]> files,
        CancellationToken cancellationToken)
    {
        foreach (var name in await AssetIndex.ReadAsync(assets, indexPath, cancellationToken).ConfigureAwait(false)) {
            await using var stream = await assets.OpenReadAsync($"{folderName}/{name}", cancellationToken).ConfigureAwait(false);
            var memoryStream = await stream.ToMemoryStreamAsync(cancellationToken).ConfigureAwait(false);
            files.Add(memoryStream.ToArray());
        }
    }

    // The fonts to Avalonia, at once or, where the look loads before they are read, as they are: a desktop's message
    // starts Avalonia first, so that fonts that cannot be read leave it Avalonia's own
    public static void RegisterFonts()
    {
        if (_fontsRegistered)
            return;

        _isRegisterPending = _fontFiles == null;
        if (_fontFiles == null)
            return;

        AppFontCollection.Register(_fontFiles);
        _fontsRegistered = true;
    }

    // An image of the store by its path ("images/rocket.webp", "flags/us.png"), decoded once: the
    // pages ask for the same handful over and over, and a bitmap is immutable. Null for a path
    // there is no file for, so a binding shows nothing rather than a broken image. A caller's cancel ends its own wait.
    public static Task<Bitmap?> LoadBitmapAsync(string assetPath, CancellationToken cancellationToken)
    {
        // one load, cached for every caller: no caller's cancel may end it, and what it reads, a file or a web server's
        // answer, ends by itself. One that failed is tried again by the next caller
        var load = Bitmaps.GetOrAdd(assetPath, path => LoadBitmap(path, CancellationToken.None));
        if (load.IsFaulted || load.IsCanceled) {
            // one retry, whatever the callers at once
            lock (BitmapRetryLock) {
                load = Bitmaps[assetPath];
                if (load.IsFaulted || load.IsCanceled) {
                    load = LoadBitmap(assetPath, CancellationToken.None);
                    Bitmaps[assetPath] = load;
                }
            }
        }

        return load.WaitAsync(cancellationToken);
    }

    private static async Task<Bitmap?> LoadBitmap(string assetPath, CancellationToken cancellationToken)
    {
        var stream = await Assets.TryOpenReadAsync(assetPath, cancellationToken).ConfigureAwait(false);
        if (stream == null)
            return null;

        // the decoder reads a picture's header and then its body, so it must be able to rewind: a
        // file does it where it lies, and only one fetched over HTTP is bought into memory
        await using var seekable = await stream.ToMemoryStreamIfNotSeekableAsync(cancellationToken)
            .ConfigureAwait(false);
        return new Bitmap(seekable);
    }

    // A content document of the store, finished: this class owns the provider, and
    // ContentDocuments picks the language and fills the product's names as it reads the file.
    public static Task<string> LoadDocumentAsync(string name, CancellationToken cancellationToken)
    {
        return ContentDocuments.LoadAsync(Assets, name, cancellationToken);
    }

    // An image of the store, by its name there (images/rocket.webp is "rocket.webp").
    public static string ImagePath(string name)
    {
        return $"images/{name}";
    }

    // The flag of a country, one PNG per ISO code. Null for the automatic location and for no code,
    // so a binding shows nothing.
    public static string? FlagPath(string? countryCode)
    {
        return string.IsNullOrEmpty(countryCode) || countryCode == "*" ? null : $"flags/{countryCode.ToLowerInvariant()}.png";
    }

    // The text font as a family, for the one place XAML does not reach: Poppins, then the face the
    // language shown draws its own script with, as the root view has it (TextFontConverter).
    public static FontFamily TextFont => TextFontConverter.Of(Strings.Current.CultureName);
}
