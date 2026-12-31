using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed class PotBrowserTests(SharedBrowser shared) : IDisposable
{
    private const string User = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";

    private const string LongName = "Municipaltaxesandwaterboardchargesfortheholidayhomebythelake";

    private const string Rows = """
        [...document.querySelectorAll('.for.bill li')].map(row => {
            const box = selector => row.querySelector(selector).getBoundingClientRect();
            const name = box('a'), month = box('.when'), amount = box('.n'), whole = row.getBoundingClientRect();
            const place = month.top >= name.bottom - 1 ? 'below' : month.left >= name.right ? 'beside' : 'over';
            const kept = amount.top < name.bottom && amount.left >= name.right && amount.right <= whole.right + 1;
            return `${row.querySelector('.when').checkVisibility()} ${row.querySelector('.when').textContent} ${place} ${kept}`;
        }).join('|')
        """;

    private readonly TemporaryHost _host = new();

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData(390, LongName, "below")]
    [InlineData(1280, "Tax", "beside")]
    public async Task Each_bill_shows_its_month_and_the_amounts_stay_in_one_column(int width, string name, string place)
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        _host.UseKestrel(0);
        _host.StartServer();
        var address = _host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var account = _host.Services.GetRequiredService<TransactionStore>()
            .AddAccount("NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint");
        _host.Services.GetRequiredService<BalanceStore>()
            .Add(new Balance(account, new DateOnly(2026, 12, 30), 5000, User));
        AddBill(name, 1200);
        AddBill("Insurance", 600);

        await using var chrome = await shared.Browser.NewTab();
        await chrome.Send("Emulation.setDeviceMetricsOverride",
            new { width, height = 900, deviceScaleFactor = 1, mobile = false });
        await chrome.Send("Page.navigate", new { url = $"http://localhost:{new Uri(address).Port}/aanmelden" });
        await chrome.WaitFor("document.querySelector('button[name=nep]') !== null && document.readyState === 'complete'");
        await chrome.Text("document.querySelector('button[name=nep]').click()");
        await chrome.WaitFor("location.pathname === '/' && document.readyState === 'complete'");

        var row = $"true month not known {place} true";
        Assert.Equal($"{row}|{row}", await chrome.Text(Rows));
        Assert.Equal("1", await chrome.Text(
            "new Set([...document.querySelectorAll('.for.bill li .n')].map(n => Math.round(n.getBoundingClientRect().right))).size"));
        Assert.Equal("true", await chrome.Text("document.documentElement.scrollWidth <= innerWidth"));
    }

    private void AddBill(string name, decimal amount) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Home", name, null, LineKind.Bill, new AmountVersion(amount, Rhythm.Yearly, null)), User);
}
