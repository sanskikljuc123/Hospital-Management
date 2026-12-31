using System.Net;
using System.Text.Json;
using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// The server's answer to the one request a scenario is about: accepted or refused. Reqnroll gives every step class of a
/// scenario the same instance.
/// </summary>
[Binding]
public sealed class LastAnswer
{
    private (HttpStatusCode Status, string Body, Action<JsonElement> CheckAccepted)? _answer;

    /// <summary>Keeps the answer for the step that says whether the request is accepted or refused.</summary>
    /// <param name="answer">The status and the raw body.</param>
    /// <param name="checkAccepted">Checks that an accepted answer has what was asked for, not just any body (rule 1).</param>
    public void Set((HttpStatusCode Status, string Body) answer, Action<JsonElement> checkAccepted) =>
        _answer = (answer.Status, answer.Body, checkAccepted);

    [Then("the request is accepted")]
    public void Accepted()
    {
        var (status, body, check) = Answer;
        Assert.Equal(HttpStatusCode.OK, status);
        using var json = JsonDocument.Parse(body);
        check(json.RootElement);
    }

    // From the ownership or role check, which says nothing (R-017, Q-073): a 403 with a reason, or a 404, comes from
    // another check (assertion rule 21).
    [Then("the request is refused")]
    public void Refused() => Assert.Equal((HttpStatusCode.Forbidden, ""), (Answer.Status, Answer.Body));

    private (HttpStatusCode Status, string Body, Action<JsonElement> CheckAccepted) Answer =>
        _answer ?? throw new InvalidOperationException("The scenario has sent no request whose answer it can check");
}
