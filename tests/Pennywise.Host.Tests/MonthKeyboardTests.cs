using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed class MonthKeyboardTests : IDisposable
{
    private const string User = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";

    private readonly TemporaryHost _host = new();
    private string _address = "";
    private long _line;

    private readonly SharedBrowser shared;

    public MonthKeyboardTests(SharedBrowser browser)
    {
        shared = browser;
        _host.StopWhenStartFails(() =>
        {
            _host.Settings["Auth:FakeLogin:Enabled"] = "true";
            _host.Settings["Auth:AllowedUsers:0"] = User;
            _host.UseKestrel(0);
            _host.StartServer();
            var address = _host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            _address = $"http://localhost:{new Uri(address).Port}";
            _line = _host.Services.GetRequiredService<BudgetStore>().AddLine(new NewLine("joint", "Gifts", "Birthday of Bo", null,
                LineKind.Bill, new AmountVersion(75m, Rhythm.Yearly, null)), User);
        });
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task With_the_keyboard_a_month_is_saved_only_after_Enter()
    {
        await using var chrome = await shared.Browser.NewTab();
        await chrome.Send("Page.navigate", new { url = $"{_address}/aanmelden?returnUrl=/budget%3Fwithout%3Dmonth" });
        await chrome.WaitFor("document.readyState === 'complete' && document.querySelector('button[name=nep]') !== null");
        await chrome.Text("document.querySelector('button[name=nep]').click()");
        await chrome.WaitFor("document.readyState === 'complete' && document.querySelector('select[data-month]') !== null");
        await chrome.Text("document.querySelector('select[data-month]').focus()");

        await Press(chrome, "ArrowDown", 40);

        Assert.Empty(Months());
        Assert.Equal("false", await chrome.Text("document.querySelector('[data-set]').hidden"));

        await Press(chrome, "Enter", 13);
        await chrome.WaitFor("document.querySelector('.saved') !== null");

        Assert.Equal(1, Months()[_line]);
    }

    [Fact]
    public async Task A_chosen_month_of_a_new_line_stays_while_Every_is_typed_again_and_goes_when_it_is_monthly()
    {
        await using var chrome = await shared.Browser.NewTab();
        await chrome.Send("Page.navigate", new { url = $"{_address}/aanmelden?returnUrl=/budget/regel" });
        await chrome.WaitFor("document.readyState === 'complete' && document.querySelector('button[name=nep]') !== null");
        await chrome.Text("document.querySelector('button[name=nep]').click()");
        await chrome.WaitFor("document.readyState === 'complete' && document.querySelector('form[data-add]') !== null");
        const string type = "(name, value) => { const field = document.querySelector('form[data-add]').elements[name]; "
            + "field.value = value; field.dispatchEvent(new Event('input', { bubbles: true })); }";
        const string month = "document.querySelector('form[data-add]').elements.Month.value";

        await chrome.Text($"(type => {{ type('Every', '3'); type('Month', '4'); type('Every', ''); type('Every', '6'); }})({type})");

        Assert.Equal("4", await chrome.Text(month));

        await chrome.Text($"({type})('Every', '1')");
        await chrome.Text("document.querySelector('form[data-add]').dispatchEvent(new Event('submit', { cancelable: true }))");

        Assert.Equal("", await chrome.Text(month));
    }

    private IReadOnlyDictionary<long, int> Months() => _host.Services.GetRequiredService<BalanceStore>().DueMonths();

    private static async Task Press(Tab chrome, string key, int code)
    {
        foreach (var type in new[] { "rawKeyDown", "keyUp" })
            await chrome.Send("Input.dispatchKeyEvent", new { type, key, code = key, windowsVirtualKeyCode = code });
    }
}
