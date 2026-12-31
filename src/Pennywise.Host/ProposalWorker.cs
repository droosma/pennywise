using System.Text.Json;
using System.Threading.Channels;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model;

namespace Pennywise.Host;

public sealed record ProposingModel(
    string Name, int Limit, Func<string, string, JsonElement, CancellationToken, Task<ModelAnswer>> Ask);

public abstract record ModelState
{
    private ModelState()
    {
    }

    public sealed record Off : ModelState;

    public sealed record Away(DateTimeOffset Since) : ModelState;

    public sealed record Working(int Done, int Total) : ModelState;

    public sealed record Ready : ModelState;
}

public sealed class ProposalWorker : BackgroundService
{
    private const int AtOnce = 4;
    private const int Attempts = 2;

    private static readonly TimeSpan[] Waits =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private readonly OpenQuestions _open;
    private readonly TransactionStore _transactions;
    private readonly BudgetStore _budget;
    private readonly SettlementStore _settlements;
    private readonly ProposalStore _proposals;
    private readonly Importer _importer;
    private readonly TimeProvider _time;
    private readonly ILogger<ProposalWorker> _logger;
    private readonly ProposingModel? _model;
    private readonly BankNames _names;
    private readonly Channel<bool> _wake =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Lock _progress = new();

    private DateTimeOffset? _awaySince;
    private int _done;
    private volatile ModelState _state;

    public ProposalWorker(
        OpenQuestions open, TransactionStore transactions, BudgetStore budget, ProposalStore proposals, Importer importer,
        TimeProvider time, ILogger<ProposalWorker> logger, BankNames names, SettlementStore settlements,
        ProposingModel? model = null)
    {
        (_open, _transactions, _budget, _proposals) = (open, transactions, budget, proposals);
        (_importer, _time, _logger, _names, _model) = (importer, time, logger, names, model);
        _state = model is null ? new ModelState.Off() : new ModelState.Ready();
        _settlements = settlements;
        budget.Written += Wake;
        settlements.Released += Wake;
        transactions.PurposeChanged += Wake;
        importer.FileImported += Wake;
        Wake();
    }

    public ModelState State => _state;

    public override void Dispose()
    {
        _budget.Written -= Wake;
        _settlements.Released -= Wake;
        _transactions.PurposeChanged -= Wake;
        _importer.FileImported -= Wake;
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_model is null)
            return;

        while (true)
        {
            await _wake.Reader.ReadAsync(stoppingToken);
            try
            {
                await AskAll(_model, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(exception, "Asking the model for proposals failed");
                _state = new ModelState.Ready();
            }
        }
    }

    private void Wake() => _wake.Writer.TryWrite(true);

    private async Task AskAll(ProposingModel model, CancellationToken stop)
    {
        var failures = 0;
        while (await Round(model, stop) is { } reason)
        {
            if (_awaySince is null)
            {
                failures = 0;
                _logger.LogWarning("No proposals for now: {Reason}. Pennywise tries again later", reason);
            }

            _awaySince ??= _time.GetUtcNow();
            _state = new ModelState.Away(_awaySince.Value);
            await Task.Delay(Waits[Math.Min(failures++, Waits.Length - 1)], _time, stop);
        }

        _awaySince = null;
        _state = new ModelState.Ready();
    }

    private async Task<string?> Round(ProposingModel model, CancellationToken stop)
    {
        var seen = _budget.LastLineAddedOrStopped();
        var lines = _budget.Lines();
        var today = BudgetForms.Today(_time);
        var open = _open.ForModel();
        var known = _proposals.Stored(open.Select(Questions.Key).ToList());
        var todo = open
            .Where(question => !(known.TryGetValue(Questions.Key(question), out var stored)
                && stored.StillStands(model.Name, PaymentPrompt.Language, seen, model.Limit)))
            .ToList();
        if (todo.Count == 0)
            return null;

        var offered = PaymentPrompt.Offered(lines, today);
        var naming = _names.Read();
        var examples = Questions.Examples(_open.Examples(), naming);
        _done = 0;
        if (_awaySince is null)
            _state = new ModelState.Working(0, todo.Count);

        string? away = null;
        var options = new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = stop };
        await Parallel.ForEachAsync(todo, options, async (question, token) =>
        {
            if (Volatile.Read(ref away) is not null)
                return;

            var key = Questions.Key(question);
            if (IsOpen(key))
            {
                var (system, user, schema) = PaymentPrompt.Make(question.ForModel(naming), lines, examples, today);
                var problem = "";
                Proposal? proposal = null;
                for (var attempt = 0; attempt < Attempts && proposal is null; attempt++)
                {
                    var answer = await model.Ask(system, user, schema, token);
                    if (answer is ModelAnswer.Away gone)
                    {
                        Volatile.Write(ref away, gone.Reason);
                        return;
                    }

                    proposal = answer is ModelAnswer.Json json ? PaymentPrompt.Read(json.Value, offered) : null;
                    problem = answer is ModelAnswer.Unusable unusable
                        ? unusable.Reason
                        : "the answer of the model does not fit the budget";
                }

                Keep(key, proposal ?? new Proposal(ProposalKind.Unknown, [], 0, problem), model.Name, seen);
                _awaySince = null;
            }

            Progress(todo.Count);
        });

        return away;
    }

    private void Keep(string key, Proposal proposal, string model, long seen)
    {
        _proposals.Save(key, proposal, model, _time.GetUtcNow(), seen, PaymentPrompt.Language);
        if (!IsOpen(key))
            _proposals.Forget(key);
    }

    private bool IsOpen(string key) => _open.ForModel().Any(question => Questions.Key(question) == key);

    private void Progress(int total)
    {
        lock (_progress)
        {
            _done++;
            if (_awaySince is null)
                _state = new ModelState.Working(_done, total);
        }
    }
}
