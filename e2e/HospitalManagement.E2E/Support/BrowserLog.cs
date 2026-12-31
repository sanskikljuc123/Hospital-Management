using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// What the browser's developer tools would show from the step on: every request, Keycloak's token answers and every
/// message box (each closed at once, so the page goes on). Reqnroll gives every step class of a scenario the same
/// instance.
/// </summary>
[Binding]
public sealed class BrowserLog
{
    private readonly BrowserSession _browser;
    private readonly List<IRequest> _requests = new();
    private readonly List<string> _dialogs = new();
    private readonly List<Task<string>> _tokenAnswers = new();
    private readonly List<int> _tokenStatuses = new();

    public BrowserLog(BrowserSession browser) => _browser = browser;

    public IReadOnlyList<IRequest> Requests { get { lock (_requests) return _requests.ToArray(); } }

    /// <summary>Each message box as "type: message", in the order they opened.</summary>
    public IReadOnlyList<string> Dialogs { get { lock (_dialogs) return _dialogs.ToArray(); } }

    public static string TokenEndpoint => $"{E2EConfig.KeycloakUrl}/realms/{E2EConfig.Realm}/protocol/openid-connect/token";

    [Given("the browser's developer tools record the network log and every message box")]
    [Given("the test records every request and every message box of the browser from now on")]
    public void Start()
    {
        var page = _browser.Page;
        page.Request += (_, r) => { lock (_requests) _requests.Add(r); };
        page.Response += (_, r) =>
        {
            if (r.Request.Method == "POST" && r.Url == TokenEndpoint)
                lock (_tokenAnswers)
                {
                    _tokenStatuses.Add(r.Status);
                    _tokenAnswers.Add(r.TextAsync());
                }
        };
        page.Dialog += async (_, d) =>
        {
            lock (_dialogs) _dialogs.Add($"{d.Type}: {d.Message}");
            await d.DismissAsync();
        };
    }

    /// <summary>The status codes of Keycloak's token answers since <see cref="Start"/>, oldest first.</summary>
    public IReadOnlyList<int> TokenStatuses { get { lock (_tokenAnswers) return _tokenStatuses.ToArray(); } }

    /// <summary>
    /// The body of Keycloak's newest token answer, while the page that received it is still open: once a page leaves,
    /// the browser drops the bodies it had not handed over, and reading one fails or never ends.
    /// </summary>
    public Task<string> LastTokenAnswerAsync()
    {
        lock (_tokenAnswers) return _tokenAnswers[^1];
    }

    /// <summary>The bodies of Keycloak's token answers since <see cref="Start"/>, oldest first.</summary>
    public Task<string[]> TokenAnswersAsync()
    {
        lock (_tokenAnswers) return Task.WhenAll(_tokenAnswers.ToArray());
    }
}
