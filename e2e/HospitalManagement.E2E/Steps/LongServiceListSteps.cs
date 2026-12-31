using System.Diagnostics;
using System.Net;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// A long list of services on the Services page (UI_TEST_DESIGN UI-BND-09, R-037). The administrator's real token,
/// taken from the browser by the Background (CatalogueEditingSteps), creates and removes the services.
/// </summary>
[Binding]
public sealed class LongServiceListSteps
{
    private readonly BrowserSession _browser;
    private readonly CatalogueEditingSteps _background;
    private readonly IReqnrollOutputHelper _output;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<int> _ids = new();
    private string[] _names = Array.Empty<string>();

    public LongServiceListSteps(BrowserSession browser, CatalogueEditingSteps background, IReqnrollOutputHelper output)
    {
        _browser = browser;
        _background = background;
        _output = output;
    }

    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);

    private string Prefix => $"E2E bulk {_tag}";

    private ILocator RowOf(int number) =>
        _browser.Page.GetByRole(AriaRole.Row).Filter(new() { HasText = $"{Prefix} {number:D3}" });

    [Given("{int} services created through the API, numbered from 001")]
    public async Task Create(int count)
    {
        _names = Enumerable.Range(1, count).Select(n => $"{Prefix} {n:D3}").ToArray();
        Assert.NotEmpty(_names); // rule 7: the loop below must have services to create
        foreach (var name in _names)
        {
            var (status, body) = await _background.Admin.PostAsync("/api/Service", new { name, description = "E2E" });
            Assert.Equal(HttpStatusCode.Created, status);
            _ids.Add(body.GetProperty("id").GetInt32());
        }
        var (listStatus, list) = await _background.Admin.GetAsync("/api/Service");
        Assert.Equal(HttpStatusCode.OK, listStatus);
        // Precondition (rule 18): one answer of the API holds them all, so a missing row is the page's doing.
        Assert.Equal(_names, list.EnumerateArray().Select(x => x.GetProperty("name").GetString()!)
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [When("the administrator opens the Services page by typing its address")]
    public async Task Open()
    {
        var watch = Stopwatch.StartNew();
        await CataloguePage.Services(_browser.Page).OpenAsync();
        // The first row only: whether all of them are there is the Then step's check, not a wait.
        // It waits longer than the limit (the default is 5 s), so a slow page fails on the limit below and says its time.
        await Assertions.Expect(RowOf(1)).ToBeAttachedAsync(new() { Timeout = 15_000 });
        watch.Stop();
        _output.WriteLine($"UI-BND-09: from typing the address to the table on the page: {watch.ElapsedMilliseconds} ms");
        // A wide limit that catches a freeze, not a small slowdown (RISK_REGISTER Q-199).
        Assert.True(watch.Elapsed <= TimeLimit,
            $"The Services page took {watch.ElapsedMilliseconds} ms to show the table, more than {TimeLimit.TotalSeconds} s");
    }

    [Then("the table shows all {int} services, without pages")]
    public async Task AllShown(int count)
    {
        // No page control: antd's pager is a list of page numbers, and the page has no other list.
        Assert.Equal(0, await _browser.Page.GetByRole(AriaRole.List).CountAsync());
        var shown = await _browser.Page.GetByRole(AriaRole.Cell).Filter(new() { HasText = Prefix }).AllInnerTextsAsync();
        Assert.Equal(count, shown.Count);
        Assert.Equal(_names, shown.Select(t => t.Trim()).Order(StringComparer.Ordinal));
    }

    [Then("scrolling the table with the mouse wheel brings the service numbered {int} into view")]
    public async Task ScrollToLast(int number)
    {
        var last = RowOf(number);
        await RowOf(1).HoverAsync(); // the wheel scrolls the table's own body (scroll.y)
        // Precondition (rule 18): the last service is out of view before the scroll, so the scroll is what shows it.
        Assert.False((await StateAsync(last)).OnScreen, $"Service {number:D3} is on screen before any scroll");
        var moves = 0;
        var state = await StateAsync(last);
        for (; moves < MaxMoves && !state.OnScreen; moves++)
        {
            await _browser.Page.Mouse.WheelAsync(0, WheelStep);
            // The wheel only starts a scroll; wait until the box has moved or cannot move further. A wheel that moved
            // nothing within 2 s is not an error here: the next one tries again, and the limit of MaxMoves still ends it.
            await last.EvaluateAsync(
                "(el, top) => new Promise(done => { const b = " + ScrollBox + "; const end = performance.now() + 2000; " +
                "const check = () => (!b || b.scrollTop !== top || b.scrollTop >= b.scrollHeight - b.clientHeight - 1 || performance.now() > end) " +
                "? done() : requestAnimationFrame(check); check(); })",
                state.ScrollTop);
            state = await StateAsync(last);
        }
        // Written, so a runner that comes near the limit shows in the output before it fails.
        _output.WriteLine($"UI-BND-09: service {number:D3} on screen after {moves} wheel moves of {WheelStep} px");
        Assert.True(state.OnScreen,
            $"Service {number:D3} not on screen after {moves} wheel moves of {WheelStep} px over the table: {state.Detail}");
    }

    /// <summary>The nearest box around the row that scrolls (the table body with scroll.y), found from the row itself.</summary>
    private const string ScrollBox =
        "(() => { let b = el.parentElement; while (b && !['auto', 'scroll'].includes(getComputedStyle(b).overflowY)) b = b.parentElement; return b; })()";

    /// <summary>
    /// Less than the 380 px the table body shows, so no step can carry the row past the view: services listed after it
    /// (the stack keeps some, Q-094) would otherwise let a 600 px step jump over it.
    /// </summary>
    private const int WheelStep = 200;

    /// <summary>Enough for about 1,000 rows of 77 px, the row height on the CI runner, at 200 px a move.</summary>
    private const int MaxMoves = 400;

    private sealed record RowState(bool OnScreen, double ScrollTop, string Detail);

    /// <summary>
    /// Whether the row's middle point is on screen and not hidden by anything, a clipping box included; with where the
    /// row and its scrolling box are and what covers the point, for the failure message.
    /// </summary>
    private static async Task<RowState> StateAsync(ILocator row)
    {
        var s = await row.EvaluateAsync<string[]>("el => { const b = " + ScrollBox + @"; const r = el.getBoundingClientRect();
            const e = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
            const what = e ? e.tagName.toLowerCase() + ' ""' + (e.textContent || '').trim().slice(0, 40) + '""' : 'nothing';
            return [String(!!e && el.contains(e)), String(b ? b.scrollTop : -1),
              `row top ${Math.round(r.top)} bottom ${Math.round(r.bottom)}, window height ${innerHeight}, ` +
              (b ? `box scrollTop ${Math.round(b.scrollTop)} of ${b.scrollHeight - b.clientHeight}, ` : 'no scrolling box, ') +
              `at the row's middle: ${what}`]; }");
        return new RowState(s[0] == "true", double.Parse(s[1], System.Globalization.CultureInfo.InvariantCulture), s[2]);
    }

    [AfterScenario]
    public async Task DeleteCreatedDataAsync()
    {
        // Assertion rule 18 exception: clean-up of synthetic data; a failure here would hide the scenario's own result.
        var statuses = new List<HttpStatusCode>();
        foreach (var id in _ids)
            statuses.Add(await _background.Admin.DeleteAsync($"/api/Service/{id}"));
        var left = statuses.Count(status => status != HttpStatusCode.NoContent);
        // Written, not asserted: services left behind would fill the service pickers of later scenarios.
        if (left > 0) _output.WriteLine($"UI-BND-09 clean-up: {left} of {_ids.Count} services not deleted");
    }
}
