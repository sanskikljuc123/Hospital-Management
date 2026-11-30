using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// R-017: records every log entry one API host writes (message, structured state, scopes, exception), which is what
/// OpenTelemetry would export (ServiceDefaults Extensions.cs). Registered through <see cref="ApiFactory"/>'s
/// replaceServices, so no production code changes. Use one capture per host: each host sets its own scope provider.
/// </summary>
public sealed class LogCapture : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();
    private TaskCompletionSource _written = NewSignal();

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    /// <summary>
    /// Every level for this provider, whatever appsettings.json filters (Microsoft.AspNetCore: Warning): an operator
    /// can switch on Debug with one setting (Q-047).
    /// </summary>
    public Action<IServiceCollection> Register => services =>
    {
        services.AddSingleton<ILoggerProvider>(this);
        services.Configure<LoggerFilterOptions>(o => o.AddFilter<LogCapture>(null, LogLevel.Trace));
    };

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose() { }

    /// <summary>Waits for a condition on the entries; a timeout says what was awaited and what was seen (rule 9).</summary>
    public async Task WaitUntilAsync(Func<IReadOnlyList<LogEntry>, bool> condition, string what, TimeSpan timeout)
    {
        var stopAt = DateTime.UtcNow + timeout;
        for (var signal = Volatile.Read(ref _written); !condition(Entries); signal = Volatile.Read(ref _written))
        {
            var remaining = stopAt - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || await Task.WhenAny(signal.Task, Task.Delay(remaining)) != signal.Task)
            {
                var seen = Entries;
                Assert.Fail($"Waited {timeout.TotalSeconds:0} s for {what}; captured {seen.Count} entries, the last: " +
                            (seen.Count > 0 ? seen[^1].ToString() : "none"));
            }
        }
    }

    private void Add(LogEntry entry)
    {
        _entries.Enqueue(entry);
        Interlocked.Exchange(ref _written, NewSignal()).TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string Describe(object? value) => value switch
    {
        IEnumerable<KeyValuePair<string, object?>> pairs => string.Join("; ", pairs.Select(p => $"{p.Key}={p.Value}")),
        _ => value?.ToString() ?? ""
    };

    private sealed class Logger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var scopes = new List<string>();
            owner._scopes.ForEachScope((scope, list) => list.Add(Describe(scope)), scopes);
            owner.Add(new LogEntry(category, logLevel, eventId, formatter(state, exception), Describe(state),
                string.Join(" | ", scopes), exception));
        }
    }
}

public sealed record LogEntry(string Category, LogLevel Level, EventId EventId, string Message, string State, string Scopes,
    Exception? Exception)
{
    public string? ExceptionText => Exception?.ToString();

    /// <summary>Everything that would leave the process: category, message, structured values, scopes, exception.</summary>
    public string Text => $"{Category} {Message} {State} {Scopes} {ExceptionText}";

    public override string ToString() => $"[{Level}] {Category} ({EventId.Id}): {Message}";
}
