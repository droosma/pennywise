using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class ScenarioPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private static readonly DateOnly January = new(2027, 1, 1);

    private readonly TemporaryHost _host = new();

    public ScenarioPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private ScenarioStore Store => _host.Services.GetRequiredService<ScenarioStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task A_new_scenario_shows_the_real_income_of_each_person_and_the_menu()
    {
        var browser = await WithIncomes();

        var made = await TemporaryHost.Submit(browser, "/scenarios", "/scenarios",
            ("name", "Job loss"), ("start", "2027-01"));
        var page = await Read(await browser.GetAsync(made.Headers.Location));

        Assert.Matches("aria-current=\"page\">(?:(?!</a>).)*>Scenarios</span></a>", page);
        Assert.Contains("Income of <bdi>Kim</bdi>", page);
        Assert.Contains("Income of <bdi>Sam</bdi>", page);
        Assert.Contains("name=\"Incomes[0].Amount\" value=\"2000,00\"", page);
        Assert.Contains("name=\"Incomes[1].Amount\" value=\"3000,00\"", page);
        Assert.Contains("come from UWV. Pennywise does not calculate them.", page);
        Assert.DoesNotContain("Not saved", page);
    }

    [Fact]
    public async Task Salary_stops_after_March_ends_the_real_income_and_leaves_the_partner()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);

        var page = await Send(browser, id,
        [
            .. Fields(("Kim", "Income", "2027-01", "", "2000,00"), ("Sam", "Income", "2027-01", "", "3000,00")),
            ("Stops[1].Month", "2027-03"), ("add", "stop:1"),
        ]);

        Assert.Contains("name=\"Incomes[1].UpTo\" value=\"2027-03\"", page);
        Assert.Contains("name=\"Incomes[0].UpTo\" placeholder", page);
        Assert.Contains("No income from April 2027 on.", page);
        Assert.Contains("<span class=\"state\">Not saved</span>", page);
        Assert.All(Scenario(id).Incomes, income => Assert.Null(income.UpTo));
    }

    [Fact]
    public async Task A_lost_job_a_benefit_in_three_steps_severance_pay_and_savings_are_saved()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);
        var budgetBefore = Budget.Incomes();

        var added = await Send(browser, id,
            [.. Fields(("Sam", "Income", "2027-01", "2027-03", "3000,00")), ("add", "benefit:1")]);
        var oneOff = await Send(browser, id,
            [.. Fields(("Sam", "Income", "2027-01", "2027-03", "3000,00")), ("add", "oneoff")]);
        var saved = await Post(browser, id,
        [
            .. Fields(
                ("Kim", "Income", "2027-01", "", "2.000"),
                ("Sam", "Income", "2027-01", "2027-03", "3000,00"),
                ("Sam", "Benefit", "2027-04", "2027-05", "2250"),
                ("Sam", "Benefit", "2027-06", "2027-12", "2100,00"),
                ("Sam", "Benefit", "2028-01", "2028-06", "1900,00")),
            ("OneOffs[0].Name", "Severance pay"), ("OneOffs[0].Month", "2027-04"), ("OneOffs[0].Amount", "10.000,00"),
            ("Savings", "15.000"), ("Keep", "5.000"),
        ]);
        var page = await Read(await browser.GetAsync(saved.Headers.Location));

        Assert.Contains("name=\"Incomes[1].From\" value=\"2027-04\"", added);
        Assert.Contains("name=\"OneOffs[0].Amount\"", oneOff);
        var scenario = Scenario(id);
        Assert.Equal(
            [
                new IncomePeriod("Sam", "Benefit", 2250m, new(2027, 4, 1), new DateOnly(2027, 5, 31)),
                new IncomePeriod("Sam", "Benefit", 2100m, new(2027, 6, 1), new DateOnly(2027, 12, 31)),
                new IncomePeriod("Sam", "Benefit", 1900m, new(2028, 1, 1), new DateOnly(2028, 6, 30)),
            ],
            scenario.Incomes.Where(income => income.Name == "Benefit"));
        Assert.Equal([new OneOff("Severance pay", 10000m, new(2027, 4, 1))], scenario.OneOffs);
        Assert.Equal(new Savings(15000m, 5000m), scenario.Savings);
        Assert.Contains("<bdi>Severance pay</bdi> <small>in April 2027</small></span><span class=\"n\">€ 10.000,00</span>", page);
        Assert.Contains("No income from July 2028 on.", page);
        Assert.Equal(budgetBefore, Budget.Incomes());
    }

    [Fact]
    public async Task A_new_job_after_a_benefit_is_a_new_period_in_the_result()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);
        (string, string, string, string, string)[] rows =
            [("Sam", "Income", "2027-01", "2027-03", "3000"), ("Sam", "Benefit", "2027-04", "2027-09", "2100")];

        var added = await Send(browser, id, [.. Fields(rows), ("add", "job:1")]);
        var saved = await Post(browser, id, Fields([.. rows, ("Sam", "New job", "2027-10", "", "2800")]));
        var result = await Read(await browser.GetAsync($"/scenarios/{id}/uitkomst"));

        Assert.Contains("name=\"Incomes[2].Name\" value=\"New job\"", added);
        Assert.Contains("name=\"Incomes[2].From\" value=\"2027-10\"", added);
        Assert.Contains("name=\"Incomes[2].Amount\">", added);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains(new IncomePeriod("Sam", "New job", 2800m, new(2027, 10, 1), null), Scenario(id).Incomes);
        Assert.Contains("October 2027", result);
    }

    [Fact]
    public async Task A_person_without_any_income_can_get_one()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);

        var page = await Send(browser, id,
            [.. Fields(("Sam", "Income", "2027-01", "", "3000")), ("add", "job:0")]);

        Assert.Contains("name=\"Incomes[1].Owner\" value=\"Kim\"", page);
        Assert.Contains("name=\"Incomes[1].Name\" value=\"New job\"", page);
        Assert.Contains("name=\"Incomes[1].From\" placeholder", page);
    }

    [Fact]
    public async Task A_new_job_without_an_amount_is_refused_at_the_field()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);
        var before = Scenario(id);

        var page = await Send(browser, id, Fields(("Sam", "Night shifts", "2027-10", "", "")));

        Assert.Contains("name=\"Incomes[0].Amount\" aria-invalid=\"true\"", page);
        Assert.Contains("<span class=\"error\">", page);
        Assert.Contains("name=\"Incomes[0].Name\" value=\"Night shifts\"", page);
        Assert.Contains("name=\"Incomes[0].From\" value=\"2027-10\"", page);
        Assert.Equivalent(before, Scenario(id), strict: true);
    }

    [Fact]
    public async Task A_large_bill_is_a_one_off_amount_below_zero()
    {
        var browser = await WithIncomes();
        var id = Store.Add("New roof", January, User);

        var saved = await Post(browser, id,
        [
            .. Fields(("Sam", "Income", "2027-01", "", "3000")),
            ("OneOffs[0].Name", "Roof"), ("OneOffs[0].Month", "2027-05"), ("OneOffs[0].Amount", "-2.500"),
        ]);
        var page = await Read(await browser.GetAsync(saved.Headers.Location));

        Assert.Equal(-2500m, Assert.Single(Scenario(id).OneOffs).Amount);
        Assert.Contains("name=\"OneOffs[0].Amount\" value=\"-2500,00\"", page);
    }

    [Theory]
    [InlineData("Incomes[0].Amount", "-2.500")]
    [InlineData("Savings", "-1")]
    [InlineData("Keep", "-1")]
    public async Task An_income_or_savings_below_zero_is_refused(string field, string typed)
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);
        var before = Scenario(id);

        var page = await Send(browser, id,
            [.. Fields(("Sam", "Income", "2027-01", "", "3000")), (field, typed)]);

        Assert.Contains("An amount cannot be below zero.", page);
        Assert.Contains($"name=\"{field}\" value=\"{typed}\"", page);
        Assert.Equivalent(before, Scenario(id), strict: true);
    }

    [Fact]
    public async Task Savings_to_keep_above_the_savings_that_count_are_refused()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);
        var before = Scenario(id);

        var page = await Send(browser, id,
            [.. Fields(("Sam", "Income", "2027-01", "", "3000")), ("Savings", "1.000"), ("Keep", "2.000")]);

        Assert.Contains("This is more than the savings that count.", page);
        Assert.Contains("name=\"Keep\" value=\"2.000\"", page);
        Assert.Equivalent(before, Scenario(id), strict: true);
    }

    [Fact]
    public async Task A_gap_without_income_is_saved_and_its_months_are_named()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Break", January, User);

        var saved = await Post(browser, id,
            Fields(("Sam", "Income", "2027-01", "2027-03", "3000"), ("Sam", "New job", "2027-06", "", "2800")));
        var page = await Read(await browser.GetAsync(saved.Headers.Location));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains("No income from April 2027 up to and including May 2027.", page);
    }

    [Fact]
    public async Task An_end_before_the_start_is_refused_at_the_field_and_the_typed_text_stays()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Wrong", January, User);

        var page = await Send(browser, id, Fields(("Sam", "Pay", "2027-05", "2027-02", "12,3,4")));

        Assert.Contains("<span class=\"error\">The end is before the start.</span>", page);
        Assert.Contains("This is not an amount.", page);
        Assert.Contains("name=\"Incomes[0].UpTo\" value=\"2027-02\" placeholder=\"yyyy-mm\" aria-invalid=\"true\"", page);
        Assert.Contains("name=\"Incomes[0].Amount\" value=\"12,3,4\"", page);
        Assert.Contains("Your changes are not saved.", page);
        Assert.Equal(2, Scenario(id).Incomes.Count);
    }

    [Theory]
    [InlineData("2027-13", "Enter a month as year-month")]
    [InlineData("2026-12", "This income starts after December 2026.")]
    public async Task A_salary_cannot_stop_in_a_month_that_does_not_fit(string month, string message)
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);

        var page = await Send(browser, id,
        [
            .. Fields(("Sam", "Income", "2027-01", "", "3000")),
            ("Stops[1].Month", month), ("add", "stop:1"),
        ]);

        Assert.Contains(message, page);
        Assert.Contains($"name=\"Stops[1].Month\" value=\"{month}\"", page);
        Assert.Contains("name=\"Incomes[0].UpTo\" placeholder", page);
    }

    [Fact]
    public async Task A_last_month_of_the_salary_that_is_not_used_is_not_lost_by_saving()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);

        var page = await Send(browser, id,
            [.. Fields(("Sam", "Income", "2027-01", "", "3000")), ("Stops[1].Month", "2027-03")]);

        Assert.Contains("to use this month, or empty the field.", page);
        Assert.Contains("name=\"Stops[1].Month\" value=\"2027-03\"", page);
        Assert.Equal(2, Scenario(id).Incomes.Count);
    }

    [Fact]
    public async Task A_removed_row_is_gone_only_after_saving()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Less", January, User);

        var page = await Send(browser, id,
        [
            .. Fields(("Kim", "Income", "2027-01", "", "2000"), ("Sam", "Income", "2027-01", "", "3000")),
            ("remove", "income:0"),
        ]);

        Assert.DoesNotContain("value=\"2000\"", page);
        Assert.Contains("name=\"Incomes[0].Amount\" value=\"3000\"", page);
        Assert.Equal(2, Scenario(id).Incomes.Count);
    }

    [Fact]
    public async Task A_removed_one_off_amount_leaves_the_other_rows()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Less", January, User);

        var page = await Send(browser, id,
        [
            .. Fields(("Sam", "Income", "2027-01", "", "3000")),
            ("OneOffs[0].Name", "Severance pay"), ("OneOffs[0].Month", "2027-04"), ("OneOffs[0].Amount", "10000"),
            ("OneOffs[1].Name", "Holiday pay"), ("OneOffs[1].Month", "2027-05"), ("OneOffs[1].Amount", "1500"),
            ("remove", "oneoff:1"),
        ]);

        Assert.DoesNotContain("Holiday pay", page);
        Assert.Contains("name=\"OneOffs[0].Name\" value=\"Severance pay\"", page);
        Assert.Contains("name=\"Incomes[0].Amount\" value=\"3000\"", page);
    }

    [Fact]
    public async Task A_name_that_is_taken_is_refused_on_both_pages()
    {
        var browser = await WithIncomes();
        Store.Add("Job loss", January, User);
        var id = Store.Add("Other", January, User);

        var list = await Read(await TemporaryHost.Submit(browser, "/scenarios", "/scenarios",
            ("name", "job loss"), ("start", "2027-01")));
        var edit = await Send(browser, id, [.. Fields(), ("Name", "Job loss")]);

        Assert.Contains("There is already a scenario named “job loss”.", list);
        Assert.Contains("There is already a scenario named “Job loss”.", edit);
        Assert.Equal("Other", Scenario(id).Name);
    }

    [Fact]
    public async Task A_scenario_is_copied_and_removed_only_after_a_question()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);

        await TemporaryHost.Submit(browser, "/scenarios", "/scenarios?handler=Copy", ("id", $"{id}"));
        var list = await Read(await browser.GetAsync("/scenarios"));
        var question = await Read(await browser.GetAsync($"/scenarios?weg={id}"));

        Assert.Contains("Job loss (copy)", list);
        Assert.Contains("Starts in January 2027", list);
        Assert.DoesNotContain("Do you want to remove", list);
        Assert.Contains("Do you want to remove this scenario?", question);
        Assert.Equal(2, Store.All().Count);

        await TemporaryHost.Submit(browser, $"/scenarios?weg={id}", "/scenarios?handler=Remove", ("id", $"{id}"));

        Assert.Equal("Job loss (copy)", Assert.Single(Store.All()).Name);
    }

    [Fact]
    public async Task Making_changing_copying_and_removing_a_scenario_leaves_the_Excel_file_alone()
    {
        var browser = await WithIncomes();
        var rent = Budget.AddLine(new NewLine("joint", "Home", "Rent", null, LineKind.Bill,
            new AmountVersion(900m, Rhythm.Monthly, null)), User);
        var follower = _host.Services.GetRequiredService<ExcelFollower>();
        await follower.StopAsync(CancellationToken.None);
        var written = follower.State.LastSuccess;
        var file = File.ReadAllBytes(follower.FilePath);

        await TemporaryHost.Submit(browser, "/scenarios", "/scenarios", ("name", "Job loss"), ("start", "2027-01"));
        var id = Assert.Single(Store.All()).Id;
        await Post(browser, id,
            [.. Fields(("Kim", "Income", "2027-01", "", "2000,00"), ("Sam", "Income", "2027-01", "2027-03", "3000,00"))]);
        await TemporaryHost.Submit(browser, $"/scenarios/{id}/kosten", $"/scenarios/{id}/kosten",
            ("rows[0].Line", $"{rent}"), ("rows[0].Kind", "Stops"), ("rows[0].From", "2027-01"));
        await browser.GetStringAsync($"/scenarios/{id}/uitkomst");
        await Copy(browser, id);
        await TemporaryHost.Submit(browser, $"/scenarios?weg={id}", "/scenarios?handler=Remove", ("id", $"{id}"));
        await follower.StopAsync(CancellationToken.None);

        Assert.NotNull(written);
        Assert.Single(Assert.Single(Store.All()).Cuts);
        Assert.Equal(written, follower.State.LastSuccess);
        Assert.Equal(file, File.ReadAllBytes(follower.FilePath));

        Budget.AddLine(new NewLine("joint", "Home", "Power", null, LineKind.Bill,
            new AmountVersion(100m, Rhythm.Monthly, null)), User);
        await follower.StopAsync(CancellationToken.None);

        Assert.NotEqual(file, File.ReadAllBytes(follower.FilePath));
    }

    [Fact]
    public async Task A_second_copy_gets_a_number()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);

        await Copy(browser, id);
        await Copy(browser, id);

        Assert.Equal(["Job loss", "Job loss (copy 2)", "Job loss (copy)"],
            Store.All().Select(scenario => scenario.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_copy_of_the_longest_name_is_shortened_to_fit()
    {
        var browser = await WithIncomes();
        var name = new string('a', 100);
        var id = Store.Add(name, January, User);

        await Copy(browser, id);
        await Copy(browser, id);

        Assert.Equal(
            [new string('a', 91) + " (copy 2)", new string('a', 93) + " (copy)", name],
            Store.All().Select(scenario => scenario.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_scenario_that_is_gone_says_so_on_the_list()
    {
        var browser = await WithIncomes();

        var response = await browser.GetAsync("/scenarios/99");
        var page = await Read(await browser.GetAsync(response.Headers.Location));

        Assert.Contains("This scenario does not exist any more.", page);
    }

    [Fact]
    public async Task A_form_without_the_antiforgery_token_saves_nothing()
    {
        var browser = await WithIncomes();
        var id = Store.Add("Job loss", January, User);

        var response = await browser.PostAsync($"/scenarios/{id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["Name"] = "Changed" }));
        var page = await Read(await browser.GetAsync(response.Headers.Location));

        Assert.Contains("The page had expired, so", page);
        Assert.Equal("Job loss", Scenario(id).Name);
    }

    [Theory]
    [InlineData("/scenarios")]
    [InlineData("/scenarios/1")]
    public async Task Somebody_who_is_not_signed_in_cannot_reach_a_scenario(string path)
    {
        var browser = _host.CreateBrowser();
        Store.Add("Secret plan", January, User);

        var read = await browser.GetAsync(path);
        var sent = await browser.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));

        foreach (var response in new[] { read, sent })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/aanmelden", response.Headers.Location!.ToString());
        }
        Assert.Equal("Secret plan", Assert.Single(Store.All()).Name);
    }

    private static Task<HttpResponseMessage> Copy(HttpClient browser, long id) =>
        TemporaryHost.Submit(browser, "/scenarios", "/scenarios?handler=Copy", ("id", $"{id}"));

    private static (string, string)[] Fields(params (string Owner, string Name, string From, string UpTo, string Amount)[] incomes) =>
    [
        ("Name", "Job loss"), ("Start", "2027-01"), ("Savings", "0"), ("Keep", "0"),
        ("Stops[0].Owner", "Kim"), ("Stops[1].Owner", "Sam"),
        .. incomes.SelectMany((income, i) => new[]
        {
            ($"Incomes[{i}].Owner", income.Owner), ($"Incomes[{i}].Name", income.Name),
            ($"Incomes[{i}].From", income.From), ($"Incomes[{i}].UpTo", income.UpTo),
            ($"Incomes[{i}].Amount", income.Amount),
        }),
    ];

    private static async Task<string> Send(HttpClient browser, long id, (string Name, string Value)[] fields) =>
        await Read(await Post(browser, id, fields));

    private static Task<HttpResponseMessage> Post(HttpClient browser, long id, (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, $"/scenarios/{id}", $"/scenarios/{id}",
            fields.GroupBy(field => field.Name).Select(group => group.Last()).ToArray());

    private Scenario Scenario(long id) => Store.All().Single(scenario => scenario.Id == id);

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> WithIncomes()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        Budget.AddIncome(new Income("Kim", 2000m, null), User);
        Budget.AddIncome(new Income("Sam", 3000m, null), User);
        return browser;
    }
}
