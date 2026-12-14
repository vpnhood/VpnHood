using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Tunneling;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Test.Providers;

// A sink of the process log that keeps the level of each line logged with an exception whose message CreateMessage
// made, and the text of each warning and error. The log can not drop a sink, so one serves the whole run, and a test
// finds its own lines by its message
public sealed class TestLogCapture : ILoggerProvider, ILogger
{
    private const string MessagePrefix = "Test log capture: ";
    private readonly ConcurrentQueue<(LogLevel LogLevel, string Message)> _entries = new();
    private readonly ConcurrentQueue<string> _warnings = new();
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly ConcurrentQueue<string> _eventLines = new();

    // the track lines that hold a test's own text, under that text: the run's whole track log is too much to keep
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _trackLines = new();

    // the lines of any kind that hold a test's own text, under that text; the flag spares every other line of the run
    // the dictionary's IsEmpty, which takes all its locks while it is empty
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _textLines = new();
    private volatile bool _hasTextLines;
    public static TestLogCapture Instance { get; } = Create();

    // the name of the event whose lines are kept as they are written, for a test that runs alone
    public const string CapturedEventName = "TestLogCapture";

    // set, a Debug line with this text fails, as a sink that cannot write does; for a test that runs alone
    public volatile string? FailingDebugMessage;

    private static TestLogCapture Create()
    {
        var logCapture = new TestLogCapture();
        VhLogger.AddProvider(logCapture);
        return logCapture;
    }

    // an instance method, so the sink is in the log before a test logs with the message
    public string CreateMessage() => MessagePrefix + Guid.NewGuid();

    public IReadOnlyList<LogLevel> GetLevels(string message) =>
        _entries.Where(x => x.Message == message).Select(x => x.LogLevel).ToArray();

    public IReadOnlyList<string> GetWarnings() => _warnings.ToArray();

    public IReadOnlyList<string> GetErrors() => _errors.ToArray();

    public IReadOnlyList<string> GetEventLines() => _eventLines.ToArray();

    // an instance method, so the sink is in the log before the test's sessions track anything
    public void CaptureTrackLines(string text) => _trackLines.TryAdd(text, new ConcurrentQueue<string>());

    public IReadOnlyList<string> GetTrackLines(string text) =>
        _trackLines.TryGetValue(text, out var lines) ? lines.ToArray() : [];

    // an instance method, so the sink is in the log before the test logs anything
    public void CaptureLines(string text)
    {
        _textLines.TryAdd(text, new ConcurrentQueue<string>());
        _hasTextLines = true;
    }

    public IReadOnlyList<string> GetLines(string text) =>
        _textLines.TryGetValue(text, out var lines) ? lines.ToArray() : [];

    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (exception?.Message.StartsWith(MessagePrefix, StringComparison.Ordinal) == true)
            _entries.Enqueue((logLevel, exception.Message));

        if (logLevel == LogLevel.Warning)
            _warnings.Enqueue(formatter(state, exception));

        if (logLevel == LogLevel.Error)
            _errors.Enqueue(formatter(state, exception));

        if (eventId.Name == CapturedEventName)
            _eventLines.Enqueue(formatter(state, exception));

        if (_hasTextLines) {
            var line = formatter(state, exception) + exception;
            foreach (var textLines in _textLines.Where(x => line.Contains(x.Key, StringComparison.Ordinal)))
                textLines.Value.Enqueue(line);
        }

        if (eventId.Id == GeneralEventId.Track.Id && !_trackLines.IsEmpty) {
            var line = formatter(state, exception);
            foreach (var trackLines in _trackLines.Where(x => line.Contains(x.Key, StringComparison.Ordinal)))
                trackLines.Value.Enqueue(line);
        }

        if (logLevel == LogLevel.Debug && FailingDebugMessage is { } failingMessage &&
            formatter(state, exception) == failingMessage)
            throw new InvalidOperationException("Test: the sink could not write.");
    }

    public void Dispose()
    {
    }
}
