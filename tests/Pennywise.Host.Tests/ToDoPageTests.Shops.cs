using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class ToDoPageTests
{
    private const string Accept = "/transacties?handler=Accept";

    [Fact]
    public async Task A_new_branch_of_a_known_shop_has_a_button_with_its_line_and_one_click_places_it()
    {
        var food = AddLine("Household", "Food");
        var browser = await SignedIn();
        PlacedBefore(food, "Greenmarket", 2);
        Import([Card("GREENMARKET 330 13", "11,00"), Card("PAY*GREENMARKET Smit", "90,00")]);

        var shown = await Get(browser, Page);

        Assert.Equal(["Greenmarket"], Titles(shown));
        Assert.Contains("2 branches · ", shown);
        Assert.Matches(">Food</button>\\s*<small class=\"muted\">2 of 2 times</small>", shown);
        Assert.Contains(">Accept 1 suggestion</a>", shown);
        Assert.Equal(2, Store.Unplaced().Count);

        var saved = await AcceptThese(browser, shown, Suggested(shown));

        Assert.Contains("Greenmarket: 2 payments on Food.", saved);
        Assert.Empty(Store.Unplaced());
        Assert.Empty(Rules.All());

        var undone = await Post(browser, Page, Undo, ("key", Key(saved)));

        Assert.Contains("Undone: 2 payments are questions again.", undone);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_search_counts_only_the_branches_of_the_payments_that_it_shows()
    {
        var browser = await SignedIn();
        AddLine("Household", "Food");
        Import([Card("GREENMARKET 330 13", "11,00"), Card("PAY*GREENMARKET Smit", "90,00")]);

        var shown = await Get(browser, $"{Page}&zoek=smit");

        Assert.Equal(["Greenmarket"], Titles(shown));
        Assert.Contains("1 payment<", shown);
        Assert.DoesNotContain("branches · ", shown);
    }

    [Fact]
    public async Task A_shop_whose_plain_name_is_only_on_placed_payments_is_one_row_and_its_rule_fits_the_shop()
    {
        var food = AddLine("Household", "Food");
        var browser = await SignedIn();
        PlacedBefore(food, "Greenmarket", 2);
        Import([Card("PAY*GREENMARKET Smit", "11,00"), Card("Greenmarket Station Amersf", "90,00")]);

        var shown = await Get(browser, Page);
        await Save(browser, Page, $"{food}", Values(shown), ("always", "true"));

        Assert.Equal(["Greenmarket"], Titles(shown));
        Assert.Equal("greenmarket", Assert.Single(Rules.All()).Shop);
    }

    [Fact]
    public async Task Accepting_shows_what_goes_where_and_places_only_what_keeps_its_tick()
    {
        var food = AddLine("Household", "Food");
        var browser = await SignedIn();
        foreach (var shop in new[] { "Greenmarket", "Voorbeeld Flowers", "Voorbeeld Coffee" })
            PlacedBefore(food, shop, 2);
        Import([Card("Greenmarket 07", "30,00"), Card("Voorbeeld Flowers 07", "20,00"), Card("Voorbeeld Coffee 07", "10,00")]);

        var shown = await Get(browser, $"{Page}&accept=true");
        var ticked = Regex.Matches(shown, "name=\"Accept\" value=\"([^\"]+)\" checked").Select(match => match.Groups[1].Value)
            .ToList();

        Assert.Contains("What goes where", shown);
        Assert.Equal(3, ticked.Count);
        Assert.Equal(3, Store.Unplaced().Count);

        var saved = await AcceptThese(browser, shown, ticked.Take(1));

        Assert.Contains("Greenmarket 07: 1 payment on Food.", saved);
        Assert.Equal(2, Store.Unplaced().Count);

        await Post(browser, Page, Undo, ("key", Key(saved)));

        Assert.Equal(3, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_suggestion_for_a_shop_that_somebody_else_answered_meanwhile_is_left_out_and_named()
    {
        var food = AddLine("Household", "Food");
        var browser = await SignedIn();
        PlacedBefore(food, "Greenmarket", 2);
        PlacedBefore(food, "Voorbeeld Flowers", 2);
        Import([Card("Greenmarket 07", "30,00"), Card("Voorbeeld Flowers 07", "20,00")]);
        var shown = await Get(browser, Page);
        var both = Suggested(shown).ToList();
        await AcceptThese(browser, shown, both.Take(1));

        var saved = await AcceptThese(browser, shown, both);
        var nothing = await AcceptThese(browser, shown, both.Take(1));
        var none = await AcceptThese(browser, shown, []);

        Assert.Contains("Greenmarket: already answered in another window, left out.", saved);
        Assert.Contains("Voorbeeld Flowers 07: 1 payment on Food.", saved);
        Assert.Contains("already answered in another window, left out. Nothing is saved.", nothing);
        Assert.Contains("Tick at least one suggestion. Nothing is saved.", none);
    }

    [Fact]
    public async Task A_suggestion_for_a_shop_that_got_more_payments_is_not_saved_unseen()
    {
        var food = AddLine("Household", "Food");
        var browser = await SignedIn();
        PlacedBefore(food, "Greenmarket", 2);
        Import([Card("Greenmarket 07", "30,00")]);
        var shown = await Get(browser, Page);
        Import([Card("Greenmarket 08", "30,00")]);

        var refused = await AcceptThese(browser, shown, Suggested(shown));

        Assert.Contains("Greenmarket: changed since this page was opened, left out. Nothing is saved.", refused);
        Assert.Equal(2, Store.Unplaced().Count);
    }

    [Fact]
    public async Task The_rule_of_a_tick_fits_the_shop_and_not_only_the_branch()
    {
        var food = AddLine("Household", "Food");
        var browser = await SignedIn();
        Import([Card("GREENMARKET 330 01", "30,00"), Card("CCV*GREENMARKET 330 02", "20,00")]);

        await Save(browser, Page, $"{food}", Values(await Get(browser, Page)), ("always", "true"));
        Import([Card("PAY*GREENMARKET Smit", "5,00")]);
        _host.Services.GetRequiredService<Importer>().PlaceUnplaced();

        Assert.Empty(Store.Unplaced());
        Assert.Equal("greenmarket", Assert.Single(Rules.All()).Shop);
        Assert.Contains("the shop ‘Greenmarket’", await Get(browser, "/transacties/regels"));
    }

    [Fact]
    public async Task The_timeline_names_the_suggested_line_and_its_reason_at_the_payment()
    {
        var food = AddLine("Household", "Food");
        var browser = await SignedIn();
        PlacedBefore(food, "Greenmarket", 2);
        Import([Card("Greenmarket 07", "30,00")]);

        var shown = await Get(browser, "/transacties/tijdlijn");

        Assert.Contains("<u class=\"sug\">Food, 2 of 2 times</u>", shown);
    }

    private string Card(string name, string amount) => Row("05-12-2026", amount, "", name);

    private void PlacedBefore(long line, string shop, int times)
    {
        Import([.. Enumerable.Range(1, times).Select(branch => Card($"{shop} {branch}", "10,00"))]);
        foreach (var payment in Store.Unplaced())
        {
            Store.Place(payment.Id, new Placement.OnLines([(line, payment.Transaction.Amount)]), new PlacedBy.Person(User));
        }
    }

    private static IEnumerable<string> Suggested(string page) =>
        Regex.Matches(page, "<button class=\"plain\" name=\"Accept\" value=\"([^\"]+)\"").Select(match => match.Groups[1].Value);

    private async Task<string> AcceptThese(HttpClient browser, string shown, IEnumerable<string> values)
    {
        var response = await browser.PostAsync(Accept, Form(shown,
            [("terug", Page), .. values.Select(value => ("Accept", value))]));
        return await Get(browser, response.Headers.Location!.OriginalString);
    }
}
