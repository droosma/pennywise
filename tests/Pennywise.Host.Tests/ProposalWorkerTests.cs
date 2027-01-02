using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model;
using Pennywise.Model.Tests;

namespace Pennywise.Host.Tests;

public sealed class ProposalWorkerTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = "aad:test:sam";
    private const string Bills = "NL00TEST0123456789";

    private readonly string _root = TemporaryFolders.Create("test");
    private readonly RecordingTime _time = new();
    private readonly FakeModel _model = new();
    private readonly Recorder _log = new();
    private readonly TransactionStore _transactions;
    private readonly BudgetStore _budget;
    private readonly ProposalStore _proposals;
    private readonly Importer _importer;
    private readonly long _line;

    private Database? _database;

    public ProposalWorkerTests()
    {
        var database = _database = new Database(_root);
        Migrator.Run(database, development: true);
        _transactions = new TransactionStore(database);
        _budget = new BudgetStore(database, _time);
        _proposals = new ProposalStore(database);
        _importer = new Importer(_transactions);
        _transactions.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        _line = AddLine("Water");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Ten_groups_give_ten_proposals_with_never_more_than_four_questions_at_once()
    {
        Import(10);
        _model.Held = new SemaphoreSlim(0);
        using var worker = Worker();

        await worker.StartAsync(CancellationToken.None);
        await Until(() => _model.Running == 4);
        Assert.Equal(new ModelState.Working(0, 10), worker.State);
        _model.Held.Release(10);
        await Until(() => worker.State is ModelState.Ready);

        Assert.Equal(10, Proposals().Count);
        Assert.Equal(10, _model.Questions.Count);
        Assert.Equal(4, _model.Most);
        Assert.All(Proposals().Values, proposal => Assert.Equal([_line], proposal.LineIds));
        Assert.DoesNotContain(_model.Questions, question => question.Contains("NL00TEST"));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_model_that_is_away_is_tried_after_1_5_and_15_minutes_and_loses_no_group()
    {
        Import(10);
        _model.Away = true;
        using var worker = Worker();
        var since = _time.GetUtcNow();

        await worker.StartAsync(CancellationToken.None);
        foreach (var (minutes, tries) in new[] { (1, 1), (5, 2), (15, 3), (15, 4) })
        {
            await Until(() => _time.Waits.Count == tries);
            Assert.Equal(TimeSpan.FromMinutes(minutes), _time.Waits.Last());
            Assert.Equal(new ModelState.Away(since), worker.State);
            Assert.Empty(Proposals());
            if (tries == 4)
                _model.Away = false;
            _time.Advance(TimeSpan.FromMinutes(minutes));
        }

        await Until(() => worker.State is ModelState.Ready);

        Assert.Equal(10, Proposals().Count);
        Assert.Equal(10, _model.Answered.Count);
        Assert.Equal(10, _model.Answered.Distinct().Count());
        Assert.Single(_log.Messages, message => message.Contains("the model cannot be reached"));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_stop_in_the_middle_keeps_the_finished_ones_and_the_next_start_asks_the_rest()
    {
        Import(10);
        _model.Held = new SemaphoreSlim(3);
        using (var first = Worker())
        {
            await first.StartAsync(CancellationToken.None);
            await Until(() => Proposals().Count == 3 && _model.Running == 4);
            await first.StopAsync(CancellationToken.None);
        }

        Assert.Equal(3, Proposals().Count);
        _model.Held = null;
        using var second = Worker();

        await second.StartAsync(CancellationToken.None);
        await Until(() => Proposals().Count == 10);

        Assert.Equal(10, _model.Answered.Distinct().Count());
        Assert.Equal(10, _model.Answered.Count);
        await second.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_group_that_is_answered_during_the_question_keeps_that_answer()
    {
        Import(1);
        _model.Held = new SemaphoreSlim(0);
        using var worker = Worker();
        await worker.StartAsync(CancellationToken.None);
        await Until(() => _model.Running == 1);
        var payment = Assert.Single(_transactions.Unplaced());

        _transactions.Answer([(payment.Id, new Placement.Outside("made-up gift"))], null, User);
        _model.Held.Release();
        await Until(() => worker.State is ModelState.Ready);

        Assert.Empty(Proposals(includePlaced: true));
        Assert.Equal("made-up gift", Assert.Single(Assert.Single(_transactions.Payments()).Parts).Reason);
        await worker.StopAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_that_cannot_be_used_is_asked_once_more_and_then_kept_as_unknown(bool json)
    {
        Import(1);
        _model.Answer = _ => json
            ? Json("""{"soort":"posten","posten":[999],"kans":90,"reden":"made up"}""")
            : new ModelAnswer.Unusable("the answer of the model was cut off");
        using var worker = Worker();

        await worker.StartAsync(CancellationToken.None);
        await Until(() => Proposals().Count == 1 && worker.State is ModelState.Ready);

        var proposal = Assert.Single(Proposals().Values);
        Assert.Equal(ProposalKind.Unknown, proposal.Kind);
        Assert.Equal(json
            ? "the answer of the model does not fit the budget"
            : "the answer of the model was cut off", proposal.Reason);
        Assert.Equal(2, _model.Questions.Count);
        await worker.StopAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData(80, 1)]
    [InlineData(79, 2)]
    public async Task A_changed_budget_asks_again_only_below_the_limit(int chance, int questions)
    {
        Import(1);
        _model.Chance = chance;
        using var worker = Worker();
        await worker.StartAsync(CancellationToken.None);
        await Until(() => Proposals().Count == 1 && worker.State is ModelState.Ready);

        var added = AddLine("Power");
        Import(1, from: 2);
        await Until(() => Proposals().Count == 2 && worker.State is ModelState.Ready);
        _budget.StopLine(added, new DateOnly(2027, 1, 1), User);
        await Until(() => _model.Answered.Count == (questions == 1 ? 2 : 5) && worker.State is ModelState.Ready);
        Import(1, from: 3);
        await Until(() => Proposals().Count == 3 && worker.State is ModelState.Ready);

        Assert.Equal(questions == 1 ? 3 : 6, _model.Questions.Count);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Another_model_asks_again_and_the_same_model_does_not()
    {
        Import(2);
        foreach (var (name, added, expected) in new[] { ("first", 0, 2), ("first", 1, 3), ("second", 0, 6) })
        {
            if (added > 0)
                Import(added, from: 3);
            using var worker = Worker(name);
            await worker.StartAsync(CancellationToken.None);
            await Until(() => _model.Answered.Count >= expected && worker.State is ModelState.Ready);
            await worker.StopAsync(CancellationToken.None);
            Assert.Equal(expected, _model.Questions.Count);
        }
    }

    [Fact]
    public async Task What_a_person_placed_before_is_given_as_an_example()
    {
        Import(2);
        var first = _transactions.Unplaced()[0];
        _transactions.Answer([(first.Id, new Placement.OnLines([(_line, first.Transaction.Amount)]))], null, User);
        using var worker = Worker();

        await worker.StartAsync(CancellationToken.None);
        await Until(() => Proposals().Count == 1);

        using var question = JsonDocument.Parse(Assert.Single(_model.Questions));
        var example = Assert.Single(question.RootElement.GetProperty("voorbeelden").EnumerateArray().ToList());
        Assert.Equal(_line, example.GetProperty("antwoord").GetProperty("posten")[0].GetInt64());
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failure_is_logged_and_the_next_import_asks_again()
    {
        Import(1);
        var answer = _model.Answer;
        _model.Answer = _ => throw new InvalidOperationException("made-up failure");
        using var worker = Worker();
        await worker.StartAsync(CancellationToken.None);
        await Until(() => _log.Messages.Contains("Asking the model for proposals failed")
            && worker.State is ModelState.Ready);

        _model.Answer = answer;
        Import(1, from: 2);

        await Until(() => Proposals().Count == 2);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Household_income_and_pairs_are_not_asked_until_the_pair_is_refused()
    {
        _transactions.AddAccount("NL00TEST0000000099", "Joint", AccountKind.Joint, "joint");
        var users = new Users(_database!);
        users.Add(User, "Sam Voorbeeld", _time.GetUtcNow());
        users.SetPerson(User, "Sam");
        var day = new DateOnly(2026, 12, 1);
        _importer.Import(
            [
                new BankTransaction(Bills, "P1", day, -45m, "NL00TEST0000000001", "Made Up Parking", "Overboeking", "", null, null),
                new BankTransaction(Bills, "P2", day, 45m, "NL00TEST0000000002", "Hr S Voorbeeld", "Overboeking", "", null, null),
            ],
            "knab.csv", User);
        var settlements = Settlement();
        using var worker = new ProposalWorker(
            Open(), _transactions, _budget, _proposals, _importer, _time, _log, Names(), settlements,
            new ProposingModel("test-model", 80, _model.Ask));

        await worker.StartAsync(CancellationToken.None);
        await Until(() => worker.State is ModelState.Ready);
        Assert.Empty(_model.Questions);

        var pair = Assert.Single(new TogetherProposals(_transactions, settlements, new BalanceStore(_database!),
            new DepositReader(_budget, new ReserveReader(new BalanceStore(_database!), new LinePayments(_transactions, _budget, new BalanceStore(_database!), new ExtraStore(_database!)), _budget, new ExtraStore(_database!)), _transactions, users), new Users(_database!), new ExtraStore(_database!))
            .Read().ToSettle);
        settlements.Decline([Settlements.Key(pair)], User);

        await Until(() => _model.Answered.Count == 1);
        Assert.Contains("Made Up Parking", Assert.Single(_model.Questions));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_guess_with_a_reason_in_Dutch_is_asked_again()
    {
        Import(1);
        var key = Questions.Key(Assert.Single(Questions.Group(Open().Payments())));
        _proposals.Save(key, new Proposal(ProposalKind.Outside, [], 90, "Dit is een cadeau."), "test-model",
            DateTimeOffset.UnixEpoch, _budget.LastLineAddedOrStopped(), "nl");
        using var worker = Worker();

        await worker.StartAsync(CancellationToken.None);
        await Until(() => Proposals().GetValueOrDefault(key)?.Reason == "made up");

        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_refused_guess_in_Dutch_stays_refused_and_is_not_asked_again()
    {
        Import(1);
        var key = Questions.Key(Assert.Single(Questions.Group(Open().Payments())));
        _proposals.Save(key, new Proposal(ProposalKind.Outside, [], 90, "Dit is een cadeau."), "test-model",
            DateTimeOffset.UnixEpoch, _budget.LastLineAddedOrStopped(), "nl");
        _proposals.Decline([key]);
        using var worker = Worker();

        await worker.StartAsync(CancellationToken.None);
        Import(1, from: 2);
        await Until(() => Proposals().Count == 2 && worker.State is ModelState.Ready);

        Assert.Single(_model.Questions);
        Assert.True(_proposals.Stored([key])[key].Declined);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Undoing_a_group_settled_by_hand_asks_the_model_about_its_payments()
    {
        Import(1);
        var settlements = Settlement();
        var payment = Assert.Single(_transactions.Unplaced());
        settlements.PaidFor(payment.Id, "Noor", User);
        using var worker = Worker(settlements: settlements);
        await worker.StartAsync(CancellationToken.None);
        await Until(() => worker.State is ModelState.Ready);
        Assert.Empty(_model.Questions);
        var group = Assert.Single(_transactions.Payments()).Parts[0].SettlementId!.Value;

        settlements.Undo(group);

        await Until(() => _model.Answered.Count == 1);
        Assert.Contains("Made Up 1", Assert.Single(_model.Questions));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Money_in_of_the_household_is_not_given_as_an_example()
    {
        var users = new Users(_database!);
        users.Add(User, "Sam Voorbeeld", _time.GetUtcNow());
        users.SetPerson(User, "Sam");
        var day = new DateOnly(2026, 12, 1);
        _importer.Import(
            [
                new BankTransaction(Bills, "P1", day, 45m, "NL00TEST0000000002", "Hr S Voorbeeld", "Overboeking", "", null, null),
                new BankTransaction(Bills, "P2", day, -20m, "NL00TEST0000000003", "Made Up Water", "Overboeking", "", null, null),
                new BankTransaction(Bills, "P3", day, -30m, "NL00TEST0000000004", "Made Up Power", "Overboeking", "", null, null),
            ],
            "knab.csv", User);
        _transactions.Answer(
            _transactions.Unplaced()
                .Where(payment => payment.Transaction.CounterName != "Made Up Power")
                .Select(payment => (payment.Id, (Placement)new Placement.Outside("made-up reason")))
                .ToList(),
            null, User);
        using var worker = Worker();

        await worker.StartAsync(CancellationToken.None);
        await Until(() => _model.Answered.Count == 1);

        var asked = Assert.Single(_model.Questions);
        Assert.Contains("Made Up Water", asked);
        Assert.DoesNotContain("Hr S Voorbeeld", asked);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Without_a_model_the_service_does_nothing()
    {
        Import(2);
        using var worker = new ProposalWorker(
            Open(), _transactions, _budget, _proposals, _importer, _time, _log, Names(), Settlement());

        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!;

        Assert.Equal(new ModelState.Off(), worker.State);
        Assert.Empty(Proposals());
    }

    [Fact]
    public async Task The_app_without_an_address_has_the_model_off()
    {
        using var host = new TemporaryHost();

        await host.CreateClient().GetAsync("/health");

        Assert.Equal(new ModelState.Off(), host.Services.GetRequiredService<ProposalWorker>().State);
    }

    [Fact]
    public async Task A_model_that_is_away_blocks_no_import_and_no_page_and_an_answer_forgets_the_proposal()
    {
        using var server = new FakeModelServer();
        server.Response = FakeModelServer.Http(503, "");
        using var host = new TemporaryHost();
        host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        host.Settings["Model:Url"] = server.Url.AbsoluteUri;
        host.Settings["Model:Name"] = "test-model";
        var browser = host.CreateBrowser();
        await host.SignIn(browser, Listed);
        host.Services.GetRequiredService<TransactionStore>().AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        var worker = host.Services.GetRequiredService<ProposalWorker>();

        var imported = await TemporaryHost.Upload(browser, "/transacties/inlezen",
            "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
            "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie\n" +
            $"{Bills};01-12-2026;EUR;Afschrijvingen;20,00;NL00TEST0000000003;Made Up Water;Overboeking;water;;;R1\n");
        await Until(() => worker.State is ModelState.Away);
        var page = await browser.GetStringAsync("/transacties/vragen");

        Assert.True(imported.IsSuccessStatusCode);
        Assert.Contains("To do</span> <span class=\"count\">1</span></a>", page);
        var proposals = host.Services.GetRequiredService<ProposalStore>();
        var store = host.Services.GetRequiredService<TransactionStore>();
        var key = Questions.Key(Assert.Single(Questions.Group(host.Services.GetRequiredService<OpenQuestions>().Payments())));
        proposals.Save(key, new Proposal(ProposalKind.Outside, [], 90, "made up"), "test-model", DateTimeOffset.UnixEpoch, 0, "en");

        await TemporaryHost.Submit(browser, "/transacties/vragen", "/transacties/vragen",
            ("ids", $"{Assert.Single(store.Unplaced()).Id}"), ("Other", "else"), ("Reason", "made-up gift"));

        Assert.Empty(store.Unplaced());
        Assert.Empty(proposals.For([key]));
    }

    private ProposalWorker Worker(string name = "test-model", SettlementStore? settlements = null) => new(
        Open(), _transactions, _budget, _proposals, _importer, _time, _log, Names(), settlements ?? Settlement(),
        new ProposingModel(name, 80, _model.Ask));

    private SettlementStore Settlement() => new(_database!);

    private OpenQuestions Open()
    {
        var users = new Users(_database!);
        var balances = new BalanceStore(_database!);
        var deposits = new DepositReader(_budget, new ReserveReader(balances, new LinePayments(_transactions, _budget, balances, new ExtraStore(_database!)), _budget, new ExtraStore(_database!)), _transactions, users);
        return new OpenQuestions(_transactions,
            new TogetherProposals(_transactions, Settlement(), balances, deposits, new Users(_database!), new ExtraStore(_database!)),
            new OpenProposals(_proposals, _budget, _time, deposits), balances, new ExtraStore(_database!));
    }

    private BankNames Names() => new(_transactions, new Users(_database!));

    private long AddLine(string name) => _budget.AddLine(
        new NewLine("joint", "House", name, null, LineKind.Bill, new AmountVersion(20m, Rhythm.Monthly, null)), User);

    private void Import(int groups, int from = 1) => _importer.Import(
        Enumerable.Range(from, groups)
            .Select(number => new BankTransaction(Bills, $"R{number}", new DateOnly(2026, 12, 1), -number,
                $"NL00TEST{number:0000000000}", $"Made Up {number}", "Overboeking", "made up", null, null))
            .ToList(),
        "knab.csv", User);

    private IReadOnlyDictionary<string, Proposal> Proposals(bool includePlaced = false)
    {
        var payments = includePlaced
            ? _transactions.Payments().Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction))
            : Open().Payments();
        return _proposals.For(Questions.Group(payments).Select(Questions.Key).ToList());
    }

    private static ModelAnswer.Json Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return new ModelAnswer.Json(document.RootElement.Clone());
    }

    private static async Task Until(Func<bool> done)
    {
        for (var attempt = 0; attempt < 12_000; attempt++)
        {
            if (done())
                return;

            await Task.Delay(10);
        }

        Assert.Fail("The worker did not get there in 120 seconds.");
    }

    private sealed class FakeModel
    {
        private readonly Lock _count = new();

        public FakeModel() => Answer = _ => Json($$"""{"soort":"posten","posten":[1],"kans":{{Chance}},"reden":"made up"}""");

        public Func<string, ModelAnswer> Answer { get; set; }

        public int Chance { get; set; } = 90;

        public bool Away { get; set; }

        public SemaphoreSlim? Held { get; set; }

        public int Running { get; private set; }

        public int Most { get; private set; }

        public ConcurrentQueue<string> Questions { get; } = new();

        public ConcurrentQueue<string> Answered { get; } = new();

        public async Task<ModelAnswer> Ask(string system, string user, JsonElement schema, CancellationToken stop)
        {
            if (Away)
                return new ModelAnswer.Away("the model cannot be reached");

            Questions.Enqueue(user);
            lock (_count)
                Most = Math.Max(Most, ++Running);
            try
            {
                if (Held is { } held)
                    await held.WaitAsync(stop);
                var answer = Answer(user);
                using var question = JsonDocument.Parse(user);
                Answered.Enqueue(question.RootElement.GetProperty("betaling").GetRawText());
                return answer;
            }
            finally
            {
                lock (_count)
                    Running--;
            }
        }
    }

    private sealed class RecordingTime() : FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero))
    {
        public ConcurrentQueue<TimeSpan> Waits { get; } = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Waits.Enqueue(dueTime);
            return timer;
        }
    }

    private sealed class Recorder : ILogger<ProposalWorker>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));
    }
}
