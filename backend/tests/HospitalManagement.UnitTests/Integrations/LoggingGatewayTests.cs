using Microsoft.Extensions.Logging;
using Services.Integrations;

namespace HospitalManagement.UnitTests.Integrations;

/// <summary>
/// The placeholder e-mail and SMS gateways write one log line per message and never the message itself, which can
/// hold personal data (R-042, R-017). Whether the recipient may be logged is the open part of R-042, so these tests
/// do not pin it either way.
/// </summary>
public sealed class LoggingGatewayTests
{
    private const string Body = "Your appointment on 2027-03-01 09:30:00Z is now Cancelled.";

    [Fact]
    [Trait("Risk", "R-042")]
    public async Task Email_LogsOneLineWithTheSubject_AndNotTheBody()
    {
        var log = new ListLogger<LoggingEmailService>();

        await new LoggingEmailService(log).SendAsync("patient@hospital.test", "Appointment updated", Body);

        var line = Assert.Single(log.Lines);
        Assert.Contains("Appointment updated", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Cancelled", line, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Risk", "R-042")]
    public async Task Sms_LogsOneLineWithTheLength_AndNotTheMessage()
    {
        var log = new ListLogger<LoggingSmsService>();

        await new LoggingSmsService(log).SendAsync("+38761234567", Body);

        var line = Assert.Single(log.Lines);
        Assert.Contains(Body.Length + " chars", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Cancelled", line, StringComparison.Ordinal);
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }
}
