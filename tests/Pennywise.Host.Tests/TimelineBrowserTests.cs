using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed class TimelineBrowserTests(SharedBrowser shared) : IAsyncLifetime
{
    private const string Page = "/transacties/tijdlijn";

    private const string Collisions = """
        (() => {
          const texts = [...document.querySelectorAll('.tl .ev > b, .tl .ev > .n, .tl .ev > .tag, .tl .ev > u, .tl .end > .n, .tlmon .n, .tlmon h2, .tlrow > .dt time, .tlheads .cell bdi')]
            .filter(e => e.checkVisibility())
            .map(e => {
              const range = document.createRange();
              range.selectNodeContents(e);
              const all = range.getBoundingClientRect(), box = e.getBoundingClientRect();
              const clipped = getComputedStyle(e).overflow === 'hidden';
              return { name: e.textContent.trim(), owner: e.closest('.ev, .end') ?? e,
                left: clipped ? Math.max(all.left, box.left) : all.left, right: clipped ? Math.min(all.right, box.right) : all.right,
                top: all.top + 3, bottom: all.bottom - 3 };
            });
          const found = [];
          texts.forEach((a, i) => texts.slice(i + 1).forEach(b => {
            if (a.owner !== b.owner && a.left < b.right - 1 && b.left < a.right - 1 && a.top < b.bottom - 1 && b.top < a.bottom - 1)
              found.push(`${a.name} overlaps ${b.name}`);
          }));
          const points = [...document.querySelectorAll('.tl .draw')].filter(e => e.checkVisibility()).flatMap(svg =>
            [...svg.querySelectorAll('.tr path')].flatMap(path => {
              const to = path.getScreenCTM();
              return Array.from({ length: Math.ceil(path.getTotalLength() / 3) }, (_, i) =>
                path.getPointAtLength(i * 3).matrixTransform(to));
            }));
          for (const t of texts)
            if (points.some(p => p.x > t.left && p.x < t.right && p.y > t.top && p.y < t.bottom)) found.push(`a line goes through ${t.name}`);
          return { found: [...new Set(found)].slice(0, 10), texts: texts.length, curves: points.length,
            wide: document.documentElement.scrollWidth };
        })()
        """;

    private const string CountAnswers = """
        (() => {
          const ask = window.fetch;
          window.answered = 0;
          window.fetch = async (...sent) => {
            const answer = await ask(...sent), read = answer.text.bind(answer);
            answer.text = async () => {
              const text = await read();
              setTimeout(() => window.answered++);
              return text;
            };
            return answer;
          };
        })()
        """;

    private readonly TemporaryHost _host = new();

    private Tab _tab = null!;

    private string _address = "";

    public Task InitializeAsync() => _host.StopWhenStartFails(async () =>
    {
        var today = new DateOnly(2026, 12, 15);
        Household.Fill(_host.Folder, today, "Development");
        _host.Time = new FakeTimeProvider(new DateTimeOffset(today, new TimeOnly(12, 0), TimeSpan.Zero));
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        _host.UseKestrel(0);
        _host.StartServer();
        _address = _host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        _tab = await shared.Browser.NewTab();
        await _tab.SignIn(_address);
    });

    public async Task DisposeAsync()
    {
        if (_tab is not null)
            await _tab.DisposeAsync();

        _host.Dispose();
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(1024)]
    [InlineData(390)]
    public async Task No_text_overlaps_another_and_no_line_goes_through_a_text_for_the_whole_household(int width)
    {
        await _tab.Look(width, dark: false);
        await _tab.Open($"{_address}{Page}?maanden=24");

        var found = await _tab.Evaluate(Collisions);

        Assert.Empty(found["found"]!.AsArray().Select(text => text!.GetValue<string>()));
        Assert.True(found["texts"]!.GetValue<int>() > 1000);
        Assert.True(found["curves"]!.GetValue<int>() > 1000);
        Assert.Equal(width, found["wide"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_unknown_payment_is_answered_below_itself_and_the_timeline_stays_at_the_same_place()
    {
        await _tab.Look(1280, dark: false);
        await _tab.Open(_address + Page);
        var open = await Count("document.querySelectorAll('a.ask').length");

        await OpenPanel(5);
        await _tab.Press("Escape", 27);
        Assert.Equal(0, await Count("document.querySelectorAll('.ans').length"));
        await _tab.Press("ArrowDown", 40);
        Assert.Equal(6, await Count("[...document.querySelectorAll('a.ask')].indexOf(document.activeElement)"));

        await OpenPanel(12);
        var before = await Count("Math.round(scrollY)");
        Assert.True(before > 0);
        await _tab.Evaluate("document.querySelector('.ans input[name=Always]').checked = false");
        await _tab.Evaluate("document.querySelector('.ans .more-lines').click()");
        await _tab.Navigate("document.querySelector('.ans .panel.on button.pick1[name=Pick]').click()");
        await TwoFrames();
        Assert.Equal(open - 1, await Count("document.querySelectorAll('a.ask').length"));
        Assert.Equal(before, await Count("Math.round(scrollY)"));
        Assert.Equal(1, await Count("document.querySelectorAll('.tlsaved button.undo').length"));
        Assert.True((await _tab.Evaluate("location.pathname")).GetValue<string>() == Page);
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(390)]
    public async Task The_panel_closes_with_its_button_and_with_a_click_outside(int width)
    {
        await _tab.Look(width, dark: false);
        await _tab.Open(_address + Page);

        await OpenPanel(0);
        await _tab.Evaluate("document.querySelector('.ans .shut').click()");
        Assert.Equal(0, await Count("document.querySelectorAll('.ans').length"));

        await OpenPanel(0);
        await _tab.Evaluate("document.querySelector('h1').click()");
        Assert.Equal(0, await Count("document.querySelectorAll('.ans').length"));
    }

    [Fact]
    public async Task Two_clicks_before_the_question_has_loaded_give_one_panel()
    {
        await _tab.Look(1280, dark: false);
        await _tab.Open(_address + Page);

        await _tab.Evaluate(CountAnswers);
        await _tab.Evaluate("(() => { const a = document.querySelectorAll('a.ask'); a[0].click(); a[1].click(); a[1].click(); })()");
        await _tab.WaitFor("window.answered === 3");

        Assert.Equal(1, await Count("document.querySelectorAll('.ans').length"));
        Assert.Equal(1, await Count("[...document.querySelectorAll('a.ask')].findIndex(a => a.getAttribute('aria-expanded') === 'true')"));
    }

    [Fact]
    public async Task The_search_of_the_panel_answers_with_Enter()
    {
        await _tab.Look(1280, dark: false);
        await _tab.Open(_address + Page);
        var store = _host.Services.GetRequiredService<TransactionStore>();
        var open = store.Unplaced().Count;

        await OpenPanel(0);
        await _tab.Evaluate("""
            (() => {
              document.querySelector('.ans input[name=Always]').checked = false;
              const find = document.querySelector('.ans .find');
              find.value = 'Pet food';
              find.dispatchEvent(new Event('input'));
              find.focus();
            })()
            """);
        await _tab.Press("Enter", 13, "\r", navigates: true);

        Assert.Equal(open - 1, store.Unplaced().Count);
    }

    [Fact]
    public async Task Without_script_a_click_goes_to_the_question_and_back_to_the_timeline()
    {
        await _tab.Look(1280, dark: false);
        await _tab.ScriptOff();
        await _tab.Open(_address + Page);

        await _tab.Navigate("document.querySelector('a.ask').click()");
        Assert.StartsWith("/transacties/anders/", (await _tab.Evaluate("location.pathname")).GetValue<string>());
        await _tab.Navigate("document.querySelector('.head .links a').click()");

        Assert.Equal(Page, (await _tab.Evaluate("location.pathname")).GetValue<string>());
    }

    private async Task OpenPanel(int index)
    {
        await _tab.Evaluate($"(() => {{ const a = document.querySelectorAll('a.ask')[{index}]; a.focus(); a.click(); }})()");
        await _tab.WaitFor("document.querySelector('.ans .chooser') !== null");
    }

    private async Task TwoFrames()
    {
        await _tab.Evaluate("requestAnimationFrame(() => requestAnimationFrame(() => window.drawn = true))");
        await _tab.WaitFor("window.drawn === true");
    }

    private async Task<int> Count(string expression) => (await _tab.Evaluate(expression)).GetValue<int>();
}
