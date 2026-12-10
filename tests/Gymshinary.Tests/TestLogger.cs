using Microsoft.Extensions.Logging;

namespace Gymshinary.Tests;

public class TestLogger<T> : ILogger<T>
{
    public List<string> Entries { get; } = new();
    public List<Exception> Exceptions { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Entries.Add(formatter(state, exception));
        if (exception is not null) Exceptions.Add(exception);
    }
}
