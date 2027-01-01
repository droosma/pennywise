using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed class ChooseLineBrowserTests(SharedBrowser shared) : IAsyncLifetime
{
    private const string User = "aad:test:sam";

    private const string Visible =
        "[...document.querySelectorAll('.chooser .pick1')].filter(b => b.checkVisibility())";

    private readonly TemporaryHost _host = new();

    private readonly Dictionary<string, long> _lines = [];

    private Tab _browser = null!;

    private string _address = "";

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    public Task InitializeAsync() => _host.StopWhenStartFails(async () =>
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        _host.UseKestrel(0);
        _host.StartServer();
        _address = _host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        _host.Services.GetRequiredService<Users>().Add(Household.UserId, "Sam Voorbeeld", TimeProvider.System.GetUtcNow());

        foreach (var group in Enumerable.Range(1, 8))
            foreach (var line in Enumerable.Range(1, 7))
                Add("joint", $"Group {group}", $"Cost {group}.{line}");
        Add("joint", "Home", "Insurance");
        Add("Sam", "Motorcycle", "Insurance");
        Add("Sam", "Motorcycle", "Road tax");

        Store.AddAccount("NL00TEST0123456789", "Household", AccountKind.Bills, "joint");
        Store.Import(
            [new BankTransaction("NL00TEST0123456789", "T1", new(2026, 12, 1), -30m, "NL00TEST0000000001",
                "Voorbeeld Shop", "Incasso", "Term", null, null)], "knab.csv", User);

        _browser = await shared.Browser.NewTab();
        await _browser.SignIn(_address);
    });

    public async Task DisposeAsync()
    {
        if (_browser is not null)
            await _browser.DisposeAsync();

        _host.Dispose();
    }

    [Fact]
    public async Task All_57_joint_lines_are_in_sight_in_at_most_1000_pixels()
    {
        await Open(1280);

        Assert.Equal(57, await Number($"{Visible}.length"));
        Assert.InRange(await Number("document.querySelector('.chooser').getBoundingClientRect().height"), 1, 1000);
    }

    [Fact]
    public async Task A_line_of_a_person_takes_two_presses()
    {
        await Open(1280);

        await _browser.Evaluate("document.querySelector('.seg3 a[href=\"#tab-1\"]').click()");
        await _browser.Navigate($"document.querySelector('button[value=\"{_lines["Sam Road tax"]}\"]').click()");

        Assert.Equal(_lines["Sam Road tax"], Assert.Single(Store.Payments().Single().Parts).LineId);
        Assert.Equal(1, await Number("document.querySelectorAll('.saved button.linkbutton').length"));
    }

    [Fact]
    public async Task Typing_finds_the_lines_of_all_tabs_with_the_badge_of_the_person()
    {
        await Open(1280);

        await Type("ins");

        var found = (await _browser.Evaluate($"({{ found: {Visible}.map(b => b.innerText.replace(/\\s+/g, ' ')) }})"))
            ["found"]!.AsArray().Select(text => text!.GetValue<string>());
        Assert.Equal(["Insurance Home", "Sam Insurance Motorcycle"], found);
    }

    [Fact]
    public async Task Typing_the_line_and_the_part_finds_the_part_with_the_name_of_its_line()
    {
        AddPart("Interest");
        AddPart("Repayment");
        await Open(1280);

        await Type("mortgage interest");

        var found = (await _browser.Evaluate($"({{ found: {Visible}.map(b => b.innerText.replace(/\\s+/g, ' ') + ' | ' + b.dataset.name) }})"))
            ["found"]!.AsArray().Select(text => text!.GetValue<string>());
        Assert.Equal(["Interest Home · Mortgage | Mortgage, Interest"], found);
    }

    [Fact]
    public async Task A_list_of_parts_that_the_person_opened_stays_open_after_a_tab_and_a_search()
    {
        AddPart("Interest");
        AddPart("Repayment");
        await Open(1280);
        await _browser.Evaluate("document.querySelector('.withparts details').open = true");

        await _browser.Evaluate("document.querySelector('.seg3 a[href=\"#tab-1\"]').click()");
        await _browser.Evaluate("document.querySelector('.seg3 a[href=\"#tab-0\"]').click()");
        await Type("road");
        await Type("");

        Assert.Equal(1, await Number("document.querySelectorAll('.withparts details[open]').length"));
    }

    [Fact]
    public async Task A_part_that_is_chosen_from_a_search_stays_in_sight_after_it()
    {
        AddPart("Interest");
        AddPart("Repayment");
        await Open(1280);
        await _browser.Evaluate("document.querySelector('.morelines button').click()");

        await Type("mortgage interest");
        await _browser.Evaluate("document.querySelector('.find').focus()");
        await _browser.Press("Enter", 13, "\r");

        Assert.Equal(1, await Number("document.querySelectorAll('.withparts details[open] .pick1.on').length"));
    }

    [Fact]
    public async Task Enter_on_a_line_that_is_chosen_already_leaves_it_chosen()
    {
        await Open(1280);
        await _browser.Evaluate("document.querySelector('.morelines button').click()");

        foreach (var _ in Enumerable.Range(0, 2))
        {
            await Type("road");
            await _browser.Evaluate("document.querySelector('.find').focus()");
            await _browser.Press("Enter", 13, "\r");
        }

        var chosen = (await _browser.Evaluate("({ text: document.querySelector('.savebar .chosen').textContent })"))["text"]!;
        Assert.Equal("Sam · Road tax", chosen.GetValue<string>());
    }

    [Fact]
    public async Task With_the_keyboard_only_typing_and_enter_saves_the_first_line()
    {
        await Open(1280);
        await _browser.Evaluate("document.querySelector('.find').focus()");
        foreach (var letter in "road")
            await _browser.Press($"{letter}", char.ToUpperInvariant(letter), $"{letter}");

        await _browser.Press("Enter", 13, "\r", navigates: true);

        Assert.Equal(_lines["Sam Road tax"], Assert.Single(Store.Payments().Single().Parts).LineId);
    }

    [Fact]
    public async Task A_split_over_a_joint_and_a_personal_line_is_saved_from_the_bar()
    {
        await Open(1280);

        await _browser.Evaluate("document.querySelector('.morelines button').click()");
        await _browser.Evaluate($"document.querySelector('button[value=\"{_lines["joint Insurance"]}\"]').click()");
        await _browser.Evaluate("document.querySelector('.seg3 a[href=\"#tab-1\"]').click()");
        await _browser.Evaluate($"document.querySelector('button[value=\"{_lines["Sam Road tax"]}\"]').click()");
        var chosen = (await _browser.Evaluate("({ text: document.querySelector('.savebar .chosen').textContent })"))["text"]!;
        await _browser.Navigate("document.querySelector('.savebar button').click()");

        Assert.Equal("Insurance, Sam · Road tax", chosen.GetValue<string>());
        Assert.Equal(
            new[] { _lines["joint Insurance"], _lines["Sam Road tax"] },
            Store.Payments().Single().Parts.Select(part => part.LineId!.Value).Order());
    }

    [Fact]
    public async Task The_bar_is_there_only_after_more_lines()
    {
        await Open(1280);
        const string shown = "document.querySelector('.savebar').checkVisibility() ? 1 : 0";

        var before = await Number(shown);
        await _browser.Evaluate("document.querySelector('.morelines button').click()");
        var more = await Number(shown);
        await _browser.Evaluate("document.querySelector('.morelines button').click()");

        Assert.Equal((0, 1, 0), (before, more, await Number(shown)));
    }

    [Fact]
    public async Task At_390_pixels_the_buttons_are_44_high_and_nothing_scrolls_sideways()
    {
        await Open(390);

        Assert.InRange(await Number($"Math.min(...{Visible}.map(b => b.getBoundingClientRect().height))"), 44, 200);
        Assert.False((await _browser.Read(390)).ScrollsSideways);
    }

    [Fact]
    public async Task Without_script_all_lines_are_in_sight_and_one_press_saves()
    {
        await _browser.ScriptOff();
        await Open(1280);

        Assert.Equal(59, await Number($"{Visible}.length"));
        await _browser.Navigate($"document.querySelector('button[value=\"{_lines["Sam Road tax"]}\"]').click()");

        Assert.Equal(_lines["Sam Road tax"], Assert.Single(Store.Payments().Single().Parts).LineId);
    }

    private void Add(string owner, string group, string name) =>
        _lines[owner == "Sam" || name == "Insurance" ? $"{owner} {name}" : name] =
            _host.Services.GetRequiredService<BudgetStore>().AddLine(
                new NewLine(owner, group, name, null, LineKind.Bill, new AmountVersion(10m, Rhythm.Monthly, null)), User);

    private void AddPart(string part) =>
        _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("joint", "Home", "Mortgage", part, LineKind.Bill, new AmountVersion(10m, Rhythm.Monthly, null)), User);

    private async Task Open(int width)
    {
        await _browser.Look(width, dark: false);
        await _browser.Open($"{_address}/transacties/vragen");
    }

    private async Task Type(string words) => await _browser.Evaluate(
        $"(() => {{ const find = document.querySelector('.find'); find.value = '{words}'; find.dispatchEvent(new Event('input')); }})()");

    private async Task<double> Number(string expression) =>
        (await _browser.Evaluate($"({{ value: {expression} }})"))["value"]!.GetValue<double>();
}
