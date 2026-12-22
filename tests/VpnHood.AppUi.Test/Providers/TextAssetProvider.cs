using System.Text;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppUi.Test.Providers;

// A store of one text file, as a product adds to the UI's own.
public class TextAssetProvider(string path, string text) : IAssetProvider
{
    public Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
    {
        return assetPath == path
            ? Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)))
            : throw new FileNotFoundException("The store has no such file.", assetPath);
    }
}
