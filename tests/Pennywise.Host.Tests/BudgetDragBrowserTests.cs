using System.Globalization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed class BudgetDragBrowserTests : IAsyncLifetime
{
    private const string User = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";

    private const string WithMouse = "--blink-settings=primaryHoverType=2,availableHoverTypes=2,primaryPointerType=4,availablePointerTypes=4";

    private readonly TemporaryHost _host = new();
    private Chrome _chrome = null!;
    private string _address = "";
    private long _theatre;

    public async Task InitializeAsync()
    {
        _host.Settings["Auth:FakeLogin:Enabled"] = "true";
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.UseKestrel(0);
        _host.StartServer();
        var address = _host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _address = $"http://localhost:{new Uri(address).Port}";

        _theatre = Add("Car", "Theatre", 150);
        Add("Car", "Insurance", 252);
        Add("Going out", "Cinema", 10);
        Add("Phone", "Mobile", 24);

        _chrome = await Chrome.Start(WithMouse);
        await Open(1280, "/budget?open=Car");
    }

    public async Task DisposeAsync()
    {
        await _chrome.DisposeAsync();
        _host.Dispose();
    }

    [Theory]
    [InlineData("Going out", "/budget?open=Car&open=Going%20out")]
    [InlineData("Going out", "/budget?open=Car")]
    public async Task A_line_dropped_on_an_open_or_a_closed_group_moves_and_can_be_undone(string group, string shown)
    {
        await Open(1280, shown);

        await Press(Row(_theatre));
        await MoveTo(Heading(group));

        Assert.Equal("Move here", await _chrome.Evaluate("document.querySelector('.over em').textContent"));
        Assert.Equal("Drop here for a new group",
            await _chrome.Evaluate("document.querySelector('.newg').textContent.replace('+ ', '')"));

        await Release(Heading(group));
        await _chrome.WaitFor("document.readyState === 'complete' && document.querySelector('.saved') !== null");

        Assert.Equal(group, Line(_theatre).Group);
        Assert.Contains($"Theatre is now in {group}.", await _chrome.Evaluate("document.querySelector('.saved').innerText"));
        Assert.Equal("true", await _chrome.Evaluate($"document.getElementById('regel-{_theatre}').closest('details[data-group]').open"));
        Assert.Equal("true", await _chrome.Evaluate(
            $"(r => r.top >= 0 && r.bottom <= innerHeight)(document.getElementById('regel-{_theatre}').getBoundingClientRect())"));

        await _chrome.Evaluate("document.querySelector('.saved button.undo').click()");
        await _chrome.WaitFor("document.querySelector('.saved')?.innerText.includes('Undone') === true");

        Assert.Equal("Car", Line(_theatre).Group);
    }

    [Fact]
    public async Task A_drag_of_a_row_that_shows_an_unsaved_amount_leaves_the_amount()
    {
        await Open(1280, $"/budget?regel={_theatre}&bedrag=999");
        await _chrome.Evaluate($"document.getElementById('regel-{_theatre}').open = false");

        await Press(Row(_theatre));
        await MoveTo(Heading("Going out"));
        await Release(Heading("Going out"));
        await _chrome.WaitFor("document.readyState === 'complete' && document.querySelector('.saved') !== null");

        Assert.Equal("Going out", Line(_theatre).Group);
        Assert.Equal(150m, Assert.Single(Line(_theatre).Versions).Amount);
    }

    [Fact]
    public async Task A_drop_below_the_last_group_opens_the_row_to_name_the_new_group()
    {
        await Press(Row(_theatre));
        await MoveTo(Row(_theatre));
        await MoveTo(Heading("Phone"));
        await MoveTo("document.querySelector('.newg')");
        await Release("document.querySelector('.newg')");
        await _chrome.WaitFor($"document.getElementById('regel-{_theatre}').open && document.activeElement.name === 'NewGroup'");

        await _chrome.Send("Input.insertText", new { text = "Culture" });
        foreach (var type in new[] { "keyDown", "keyUp" })
            await _chrome.Send("Input.dispatchKeyEvent",
                new { type, key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, text = "\r" });
        await _chrome.WaitFor("document.readyState === 'complete' && document.querySelector('.saved') !== null");

        Assert.Equal("Culture", Line(_theatre).Group);
    }

    [Fact]
    public async Task Escape_during_a_drag_changes_nothing()
    {
        await Press(Row(_theatre));
        await MoveTo(Heading("Going out"));
        foreach (var type in new[] { "rawKeyDown", "keyUp" })
            await _chrome.Send("Input.dispatchKeyEvent", new { type, key = "Escape", code = "Escape", windowsVirtualKeyCode = 27 });
        await Release(Heading("Going out"));

        Assert.Equal("0", await _chrome.Evaluate("document.querySelectorAll('.drag, .newg, .over, .gone').length"));
        Assert.Equal("false", await _chrome.Evaluate($"document.getElementById('regel-{_theatre}').open"));
        Assert.Equal("Car", Line(_theatre).Group);
    }

    [Fact]
    public async Task A_click_on_a_row_still_opens_it()
    {
        await Press(Row(_theatre));
        await Release(Row(_theatre));

        await _chrome.WaitFor($"document.getElementById('regel-{_theatre}').open");
    }

    [Fact]
    public async Task A_line_with_parts_is_dragged_as_one_and_a_part_is_not_dragged()
    {
        var car = Add("Car", "Road tax", 30, "car");
        var bike = Add("Car", "Road tax", 20, "bike");
        await Open(1280, "/budget?open=Car");

        Assert.Equal("0", await _chrome.Evaluate("document.querySelectorAll('summary.part[data-drag]').length"));

        await Press("document.querySelector('.r.line')");
        await MoveTo(Heading("Phone"));
        await Release(Heading("Phone"));
        await _chrome.WaitFor("document.readyState === 'complete' && document.querySelector('.saved') !== null");

        Assert.Equal(("Phone", "Phone"), (Line(car).Group, Line(bike).Group));
    }

    [Fact]
    public async Task A_drop_on_a_group_that_has_the_name_is_refused_in_the_row()
    {
        Add("Going out", "Theatre", 5);
        await Open(1280, "/budget?open=Car");

        await Press(Row(_theatre));
        await MoveTo(Heading("Going out"));
        await Release(Heading("Going out"));
        await _chrome.WaitFor($"document.getElementById('regel-{_theatre}')?.querySelector('.error') !== null");

        Assert.Equal("Theatre is already in Going out. Choose another name or group.",
            await _chrome.Evaluate($"document.getElementById('regel-{_theatre}').querySelector('.error').textContent"));
        Assert.Equal("Car", Line(_theatre).Group);
    }

    [Fact]
    public async Task A_grip_is_there_on_a_wide_screen_and_not_on_a_phone_where_the_name_stays_in_sight()
    {
        Assert.Contains("⠿", await Grip());

        await Open(390, "/budget?open=Car");

        Assert.Equal("none", await Grip());
        Assert.Equal("true", await _chrome.Evaluate($"{Row(_theatre)}.querySelector('.name').checkVisibility()"));
    }

    private Task<string> Grip() => _chrome.Evaluate($"getComputedStyle({Row(_theatre)}, '::before').content");

    private static string Row(long id) => $"document.querySelector('#regel-{id} > summary')";

    private static string Heading(string group) => $"document.querySelector('details[data-group=\"{group}\"] > summary')";

    private async Task Open(int width, string path)
    {
        await _chrome.Send("Emulation.setDeviceMetricsOverride", new { width, height = 900, deviceScaleFactor = 1, mobile = false });
        await _chrome.Send("Page.navigate", new { url = $"{_address}/aanmelden?returnUrl={Uri.EscapeDataString(path)}" });
        await _chrome.WaitFor("document.readyState === 'complete' && "
            + "document.querySelector('button[name=nep], .ledger') !== null");
        if (await _chrome.Evaluate("document.querySelector('button[name=nep]') !== null") == "true")
        {
            await _chrome.Evaluate("document.querySelector('button[name=nep]').click()");
            await _chrome.WaitFor("document.readyState === 'complete' && document.querySelector('.ledger') !== null");
        }
    }

    private async Task<(double X, double Y)> Middle(string element)
    {
        var at = (await _chrome.Evaluate(
            $"(r => `${{r.left + 60}} ${{r.top + r.height / 2}}`)(({element}).getBoundingClientRect())")).Split(' ');
        return (double.Parse(at[0], CultureInfo.InvariantCulture), double.Parse(at[1], CultureInfo.InvariantCulture));
    }

    private Task Mouse(string type, (double X, double Y) at, int buttons) => _chrome.Send("Input.dispatchMouseEvent",
        new { type, x = at.X, y = at.Y, button = type == "mouseMoved" && buttons == 0 ? "none" : "left", buttons, clickCount = 1 });

    private async Task Press(string element) => await Mouse("mousePressed", await Middle(element), 1);

    private async Task MoveTo(string element) => await Mouse("mouseMoved", await Middle(element), 1);

    private async Task Release(string element) => await Mouse("mouseReleased", await Middle(element), 0);

    private long Add(string group, string name, decimal amount, string? part = null) =>
        _host.Services.GetRequiredService<BudgetStore>().AddLine(new NewLine("joint", group, name, part, LineKind.Bill,
            new AmountVersion(amount, Rhythm.Yearly, null)), User);

    private BudgetLine Line(long id) => _host.Services.GetRequiredService<BudgetStore>().Lines().Single(line => line.Id == id);
}
