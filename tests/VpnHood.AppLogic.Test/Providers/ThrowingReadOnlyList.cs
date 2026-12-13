using System.Collections;

namespace VpnHood.AppLogic.Test.Providers;

// A list whose every read fails, as a head's that cannot be read
public class ThrowingReadOnlyList<T> : IReadOnlyList<T>
{
    public int Count => throw new InvalidOperationException("The test's list cannot be read.");
    public T this[int index] => throw new InvalidOperationException("The test's list cannot be read.");
    public IEnumerator<T> GetEnumerator() => throw new InvalidOperationException("The test's list cannot be read.");
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
