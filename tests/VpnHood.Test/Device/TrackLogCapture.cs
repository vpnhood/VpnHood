using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Test.Device;

// keeps the log's lines that hold a marker, as the log keeps its sinks for the process's life and other tests write too
internal sealed class TrackLogCapture : ILoggerProvider, ILogger
{
    private readonly string _marker;
    private readonly List<string> _lines = [];
    private bool _stopped;

    private TrackLogCapture(string marker)
    {
        _marker = marker;
    }

    public static TrackLogCapture Start(string marker)
    {
        var capture = new TrackLogCapture(marker);
        VhLogger.AddProvider(capture);
        return capture;
    }

    public IReadOnlyList<string> Lines {
        get {
            lock (_lines)
                return _lines.ToArray();
        }
    }

    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => !_stopped;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var line = formatter(state, exception);
        if (_stopped || !line.Contains(_marker))
            return;

        lock (_lines)
            _lines.Add(line);
    }

    public void Dispose()
    {
        _stopped = true;
    }
}
