using System.Reflection;
using System.Text;
using Avalonia.Platform.Storage;

namespace VpnHood.AppUi.Test.Providers;

// A file the system hands the app, as iOS hands an access key's file over, which counts its opens. A proxy: Avalonia
// lets no type of ours implement its storage file.
public class CountingStorageFile : DispatchProxy
{
    private string _text = "";
    private int _openCount;

    public int OpenCount => _openCount;

    // the proxy Create made, of a type the runtime makes, both a file and this, which no type of the solution is
    // ReSharper disable once SuspiciousTypeConversion.Global
    public IStorageFile File => (IStorageFile)this;

    public static CountingStorageFile Create(string text)
    {
        // ReSharper disable once SuspiciousTypeConversion.Global
        var file = (CountingStorageFile)Create<IStorageFile, CountingStorageFile>();
        file._text = text;
        return file;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        switch (targetMethod.Name) {
            case nameof(IStorageFile.OpenReadAsync):
                Interlocked.Increment(ref _openCount);
                return Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(_text)));

            case nameof(IDisposable.Dispose):
                return null;

            default:
                throw new NotSupportedException($"The test's file takes no {targetMethod.Name}.");
        }
    }
}
