using System.Text.Json.Nodes;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed partial class HouseholdPagesTests
{
    private static readonly string[] WithoutMenu = ["/aanmelden", "/Error"];

    private string Address => household.Host.ClientOptions.BaseAddress.ToString().TrimEnd('/');

    private static string PathOf(string address) => Ids().Replace(address.Split('?', '#')[0], "{id}");

    private static readonly string[] OpenedFromTheRowOfOneItem =
        ["/budget/regel/{id}/berekening", "/transacties/gebeurtenis/{id}", "/transacties/rekening/{id}"];

    private async Task<Tab> Signed(int width)
    {
        var tab = await shared.Browser.NewTab();
        await tab.SignIn(Address);
        await tab.Look(width, dark: false);
        return tab;
    }

    private static async Task<List<string>> Links(Tab tab, string selector) =>
        (await tab.Evaluate($"[...document.querySelectorAll('{selector}')].map(a => a.getAttribute('href'))"))
            .AsArray().Select(href => href!.GetValue<string>()).Where(href => href.StartsWith('/')).ToList();

    private static async Task<List<string>> ShownLinks(Tab tab, string selector) =>
        (await tab.Evaluate(
            $"[...document.querySelectorAll('{selector}')].filter(a => a.checkVisibility()).map(a => a.getAttribute('href'))"))
        .AsArray().Select(href => href!.GetValue<string>()).Where(href => href.StartsWith('/')).ToList();

    [Fact]
    public async Task Every_page_but_those_of_one_item_is_at_most_two_clicks_from_the_menu_and_marks_its_place()
    {
        await using var browser = await Signed(1280);
        await browser.Open(Address + "/");
        var first = await ShownLinks(browser, ".menu a");
        var reached = first.Select(PathOf).ToHashSet();
        var inClosedParts = new HashSet<string>();
        foreach (var page in first.Distinct())
        {
            await browser.Open(Address + page);
            reached.UnionWith((await ShownLinks(browser, ".menu a")).Select(PathOf));
            reached.UnionWith((await ShownLinks(browser, ".page a")).Select(PathOf));
            inClosedParts.UnionWith((await Links(browser, ".page details a")).Select(PathOf));
        }

        for (var list = "/transacties"; list.Length > 0;)
        {
            await browser.Open(Address + list);
            inClosedParts.UnionWith((await Links(browser, ".page details a")).Select(PathOf));
            list = await browser.Text(
                "[...document.querySelectorAll('nav[aria-label=Pages] a')].find(a => a.textContent === 'Show earlier')?.getAttribute('href') ?? ''");
        }

        var pages = Demo.Pages.Of(household.Host.Folder).Except(WithoutMenu).ToList();
        var further = pages.Select(PathOf).Where(page => !reached.Contains(page)).Distinct().Order().ToList();
        Assert.Equal(OpenedFromTheRowOfOneItem, further);
        Assert.Subset(inClosedParts, further.ToHashSet());

        var unmarked = new List<string>();
        foreach (var page in pages)
        {
            await browser.Open(Address + page);
            if (await browser.Text("document.querySelectorAll('.menu a[aria-current=page]').length") != "1")
                unmarked.Add(page);
        }

        Assert.Empty(unmarked);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/budget")]
    [InlineData("/budget/inkomen")]
    [InlineData("/budget/geschiedenis")]
    [InlineData("/budget/meters")]
    [InlineData("/budget/bijwerken")]
    [InlineData("/budget/inleg")]
    [InlineData("/transacties")]
    [InlineData("/transacties/tijdlijn")]
    [InlineData("/transacties/regels")]
    [InlineData("/transacties?toon=te-doen")]
    [InlineData("/transacties/voorstellen")]
    [InlineData("/transacties/samen")]
    [InlineData("/transacties/geleend")]
    [InlineData("/transacties/rekeningen")]
    [InlineData("/transacties/gebeurtenis/1")]
    [InlineData("/rekeningen")]
    [InlineData("/scenarios")]
    [InlineData("/instellingen/toegang")]
    public async Task A_list_uses_at_least_three_quarters_of_the_room_beside_the_menu_on_a_wide_screen(string page)
    {
        await using var browser = await Signed(1920);
        await browser.Open(Address + page);

        await AssertListsUseTheRoom(browser, page);
    }

    private static async Task AssertListsUseTheRoom(Tab tab, string page)
    {
        var shares = await tab.Evaluate("""
            (() => {
              const room = document.documentElement.clientWidth - document.querySelector('.menu').offsetWidth;
              const lists = 'main :is(.ledger, .tl, .tx, table, .card, .rows, .meters, .rules, .hist, .bals, .pairs, .mqs, .duegroups, .for, .side)';
              const found = [...document.querySelectorAll(lists)]
                .filter(e => e.checkVisibility() && !e.closest('.why, .news:not(.orders)'));
              const columns = [...document.querySelectorAll('.pot > div, main > .news.move, .event .cols > .box')];
              const boxes = found
                .filter(e => !found.some(other => other !== e && e.contains(other)))
                .map(e => {
                  const own = e.getBoundingClientRect();
                  const beside = columns.filter(c => !c.contains(e)).map(c => c.getBoundingClientRect())
                    .filter(c => c.top < own.bottom && c.bottom > own.top);
                  return {
                    width: own.width, top: own.top, bottom: own.bottom,
                    left: Math.min(own.left, ...beside.map(c => c.left)),
                    right: Math.max(own.right, ...beside.map(c => c.right))
                  };
                })
                .filter(r => r.width > 0 && r.left >= 0 && r.right <= innerWidth)
                .sort((a, b) => a.top - b.top);
              const rows = [];
              for (const box of boxes) {
                const row = rows.at(-1);
                if (row && box.top < row.bottom) {
                  row.left = Math.min(row.left, box.left);
                  row.right = Math.max(row.right, box.right);
                  row.bottom = Math.max(row.bottom, box.bottom);
                } else
                  rows.push({ left: box.left, right: box.right, top: box.top, bottom: box.bottom });
              }
              return rows.map(row => ({ share: (row.right - row.left) / room, top: Math.round(row.top + scrollY) }));
            })()
            """);

        Assert.NotEmpty(shares.AsArray());
        var narrow = shares.AsArray()
            .Where(row => row!["share"]!.GetValue<double>() is < 0.75 or > 1)
            .Select(row => $"{row!["share"]!.GetValue<double>():P0} at {row["top"]}");
        var wrong = string.Join(", ", narrow);
        Assert.True(wrong.Length == 0, $"{page} uses of the room: {wrong}");
    }

    [Fact]
    public async Task The_standing_orders_without_a_move_use_the_whole_width_of_a_wide_screen()
    {
        await using var browser = await Signed(1920);
        await browser.Open(Address + "/");

        var share = await browser.Evaluate("""
            (() => {
              document.querySelector('main > .news.move').remove();
              const room = document.documentElement.clientWidth - document.querySelector('.menu').offsetWidth;
              return document.querySelector('main > .news.orders .ledger').getBoundingClientRect().width / room;
            })()
            """);

        Assert.InRange(share.GetValue<double>(), 0.75, 1);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    public async Task The_timeline_of_a_few_accounts_uses_a_wide_screen_and_no_dot_covers_a_text(int wide, int narrow)
    {
        await using var browser = await Signed(1920);
        await browser.Open(Address + "/transacties/tijdlijn");
        var names = await browser.Evaluate($$"""
            (() => {
              const of = kind => [...document.querySelectorAll('.tlheads .cell.' + kind + ' bdi')].map(b => b.textContent);
              return [...of('wide').slice(0, {{wide}}), ...of('narrow').slice(0, {{narrow}})];
            })()
            """);
        try
        {
            await Show(browser, names.ToJsonString());

            Assert.Equal((wide + narrow).ToString(), await browser.Text("document.querySelectorAll('.tlheads bdi').length"));
            await AssertListsUseTheRoom(browser, "/transacties/tijdlijn");
            var covered = await browser.Text("""
                [...document.querySelectorAll('.tlrow')].flatMap(row => {
                  const texts = [...row.querySelectorAll('.cell.wide > :is(a, .ev)')].map(e => e.getBoundingClientRect());
                  return [...row.querySelectorAll('svg.draw.d circle')].map(c => c.getBoundingClientRect())
                    .filter(d => texts.some(t => d.left < t.right && d.right > t.left && d.top < t.bottom && d.bottom > t.top));
                }).length
                """);
            Assert.Equal("0", covered);
        }
        finally
        {
            await Show(browser, "null");
        }
    }

    private static Task Show(Tab tab, string names) => tab.Navigate($$"""
        (() => {
          const names = {{names}};
          for (const box of document.querySelectorAll('.lanes input[name=shown]'))
            box.checked = names === null || names.includes(box.parentElement.querySelector('bdi').textContent);
          document.querySelector('.lanes form').requestSubmit();
        })()
        """);

    private static Task<JsonNode> MenuNow(Tab tab) => tab.Evaluate("""
        ({
          width: document.querySelector('.menu').offsetWidth,
          small: document.documentElement.classList.contains('small-menu'),
          pressed: document.querySelector('.menu .fold').getAttribute('aria-pressed'),
          names: [...document.querySelectorAll('.menu .place .t')].map(t => t.textContent).join('|'),
          tips: [...document.querySelectorAll('.menu .place')].map(a => a.title).join('|'),
          fold: document.querySelector('.menu .fold').checkVisibility()
        })
        """);

    private static void AssertMenu(bool small, JsonNode menu)
    {
        Assert.Equal(small ? 68 : 236, menu["width"]!.GetValue<int>());
        Assert.Equal(small ? "true" : "false", menu["pressed"]!.GetValue<string>());
        Assert.Equal("Overview|To do|Transactions|Budget|Accounts|Scenarios", menu["names"]!.GetValue<string>());
        Assert.Equal(menu["names"]!.GetValue<string>(), menu["tips"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_menu_can_be_made_small_and_large_again_and_stays_so()
    {
        await using var browser = await Signed(1280);
        await browser.Open(Address + "/budget");
        AssertMenu(small: false, await MenuNow(browser));

        await browser.Evaluate("document.querySelector('.menu .fold').click()");
        AssertMenu(small: true, await MenuNow(browser));
        await browser.Open(Address + "/rekeningen");
        AssertMenu(small: true, await MenuNow(browser));

        await browser.Evaluate("document.querySelector('.menu .fold').focus()");
        await browser.Press("Enter", 13, "\r");
        AssertMenu(small: false, await MenuNow(browser));
        await browser.Press("[", 219, "[");
        AssertMenu(small: true, await MenuNow(browser));
        await browser.Open(Address + "/budget");
        AssertMenu(small: true, await MenuNow(browser));
        await browser.Press("[", 219, "[");
        AssertMenu(small: false, await MenuNow(browser));
    }

    [Fact]
    public async Task A_bracket_typed_in_a_field_does_not_switch_the_menu()
    {
        await using var browser = await Signed(1280);
        await browser.Open(Address + "/transacties");
        await browser.Evaluate("document.querySelector('input[type=search]').focus()");

        await browser.Press("[", 219, "[");

        Assert.Equal("[", await browser.Text("document.querySelector('input[type=search]').value"));
        AssertMenu(small: false, await MenuNow(browser));
    }

    [Fact]
    public async Task Without_script_the_menu_is_large_and_has_no_button_to_make_it_small()
    {
        await using var browser = await Signed(1280);
        await browser.Open(Address + "/budget");
        await browser.Evaluate("document.querySelector('.menu .fold').click()");
        await browser.ScriptOff();

        await browser.Open(Address + "/budget");
        var menu = await MenuNow(browser);

        Assert.Equal(236, menu["width"]!.GetValue<int>());
        Assert.False(menu["fold"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_choice_of_the_menu_is_set_before_the_page_is_drawn()
    {
        await using var browser = await Signed(1280);
        await browser.Open(Address + "/budget");

        var script = await browser.Text(
            "(s => s !== null && !s.defer && !s.async && s.type !== 'module')(document.querySelector('head script[src=\"/menu.js\"]'))");

        Assert.Equal("true", script);
    }

    [Theory]
    [InlineData("/Error")]
    [InlineData("/aanmelden")]
    public async Task The_sign_in_page_and_the_error_page_have_no_menu(string path)
    {
        await using var browser = await shared.Browser.NewTab();
        await browser.Open(Address + path);

        Assert.Equal("0", await browser.Text("document.querySelectorAll('nav').length"));
    }

    [Theory]
    [InlineData(1280, false)]
    [InlineData(1280, true)]
    [InlineData(820, false)]
    [InlineData(390, false)]
    public async Task A_long_name_999_to_do_and_unsaved_amounts_fit_beside_the_menu(int width, bool small)
    {
        await using var browser = await Signed(width);
        await browser.Open(Address + "/budget/bijwerken");
        if (small)
            await browser.Evaluate("document.querySelector('.menu .fold').click()");

        var found = await browser.Evaluate("""
            (() => {
              document.querySelector('.menu .account bdi').textContent = 'Maximiliaan-Alexander Voorbeeld-van den Testenbroek';
              for (const count of document.querySelectorAll('.count')) count.textContent = '999';
              const field = document.querySelector('input.n');
              field.value = '123,00';
              field.dispatchEvent(new Event('input', { bubbles: true }));
              const menu = document.querySelector('.menu'), bar = document.querySelector('.menubar');
              const save = document.querySelector('.savebar').getBoundingClientRect();
              const phone = bar.checkVisibility();
              return {
                sideways: document.documentElement.scrollWidth - document.documentElement.clientWidth,
                menuSideways: phone ? 0 : menu.scrollWidth - menu.clientWidth,
                beside: phone ? save.left : save.left - menu.getBoundingClientRect().right,
                below: phone ? bar.getBoundingClientRect().top - save.bottom : innerHeight - save.bottom
              };
            })()
            """);

        Assert.Equal(0, found["sideways"]!.GetValue<int>());
        Assert.Equal(0, found["menuSideways"]!.GetValue<int>());
        Assert.Equal(0, found["beside"]!.GetValue<double>());
        Assert.Equal(0, found["below"]!.GetValue<double>());
    }

    [Fact]
    public async Task On_a_phone_the_bar_has_four_places_and_More_opens_the_whole_menu()
    {
        await using var browser = await Signed(390);
        await browser.Open(Address + "/scenarios");
        var bar = await browser.Text(
            "[...document.querySelectorAll('.menubar > * > span:not(.count)')].map(s => s.textContent).join('|')");
        const string shown = "[...document.querySelectorAll('.menu a')].filter(a => a.checkVisibility()).length";

        var closed = await browser.Text(shown);
        await browser.Evaluate("document.querySelector('.menubar button').click()");
        var open = await browser.Text(shown);

        Assert.Equal("Overview|To do|Budget|Accounts|More", bar);
        Assert.Equal("true", await browser.Text("document.querySelector('.menubar button').getAttribute('aria-current')"));
        Assert.Equal("0", closed);
        Assert.Equal(await browser.Text("document.querySelectorAll('.menu a').length"), open);
    }
}
