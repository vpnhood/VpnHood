using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.Net.Toolkit.Assets;

/// <summary>
/// Provides several providers read as one: an asset is asked of each in turn, and the first that has it answers.
/// </summary>
/// <remarks>
/// What an app lays over a shared store, such as its own logo, shadows the store's file at the same path, and
/// everything else still comes from the store. Only what a provider classes as absent falls through: a file it finds and
/// cannot open fails where it is, so a broken override is not silently replaced by the default.
/// </remarks>
public class CompositeAssetProvider : IAssetProvider
{
    private readonly IReadOnlyList<IAssetProvider> _providers;

    /// <summary>Initializes a new instance of the <see cref="CompositeAssetProvider"/> class.</summary>
    /// <param name="providers">The providers, in the order they are asked.</param>
    /// <exception cref="ArgumentException"><paramref name="providers"/> is empty.</exception>
    public CompositeAssetProvider(IReadOnlyList<IAssetProvider> providers)
    {
        if (providers.Count == 0)
            throw new ArgumentException("A composite asset provider needs at least one provider.", nameof(providers));

        _providers = providers;
    }

    /// <summary>
    /// Creates a provider that reads several zips as one: an asset comes from the first zip that has it.
    /// </summary>
    /// <remarks>
    /// Each zip is extracted into a folder of its own, as a <see cref="ZipAssetProvider"/> deletes any other copy in its
    /// folder: the first zip into <paramref name="extractFolderPath"/>, the next ones beside it, into that path with
    /// <c>-1</c>, <c>-2</c> and so on at its end.
    /// </remarks>
    /// <param name="zips">The zips, in the order they are asked.</param>
    /// <param name="extractFolderPath">The folder the first zip is extracted into, its provider's alone.</param>
    /// <returns>The provider of all the zips.</returns>
    /// <exception cref="ArgumentException"><paramref name="zips"/> is empty.</exception>
    public static CompositeAssetProvider FromZips(IReadOnlyList<IAsset> zips, string extractFolderPath)
    {
        // a separator at the end would put the other folders inside the first, whose provider deletes them
        var firstFolderPath = Path.TrimEndingDirectorySeparator(extractFolderPath);
        var providers = new List<IAssetProvider>();
        for (var i = 0; i < zips.Count; i++) {
            // the first has no number, so a zip that was alone keeps its copy when another comes after it
            var folderPath = i == 0 ? firstFolderPath : $"{firstFolderPath}-{i}";
            providers.Add(new ZipAssetProvider(zips[i], folderPath));
        }

        return new CompositeAssetProvider(providers);
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
    {
        foreach (var provider in _providers) {
            var stream = await provider.TryOpenReadAsync(assetPath, cancellationToken).Vhc();
            if (stream != null)
                return stream;
        }

        throw new AssetNotFoundException(assetPath);
    }
}
