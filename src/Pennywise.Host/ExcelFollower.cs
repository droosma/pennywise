using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Excel;

namespace Pennywise.Host;

public sealed record FollowState(DateTimeOffset? LastSuccess, string? LastError, DateTimeOffset? BehindSince);

public sealed class ExcelFollower : IHostedService, IDisposable
{
    public const string FileName = "Pennywise.xlsx";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NewDayCheck = TimeSpan.FromHours(1);

    private readonly BudgetStore _store;
    private readonly Users _users;
    private readonly BalanceStore _balances;
    private readonly TransactionStore _transactions;
    private readonly ReserveReader _reserves;
    private readonly ExtraStore _extra;
    private readonly TimeProvider _time;
    private readonly ILogger<ExcelFollower> _logger;
    private readonly Lock _state = new();
    private readonly Lock _writing = new();
    private readonly ITimer _timer;

    private long _changes;
    private long _written;
    private DateOnly? _writtenFor;
    private FollowState _current = new(null, null, null);

    public ExcelFollower(string folder, BudgetStore store, Users users, BalanceStore balances, TransactionStore transactions,
        ExtraStore extra, TimeProvider time, ILogger<ExcelFollower> logger)
    {
        (_store, _users, _time, _logger) = (store, users, time, logger);
        (_balances, _transactions, _reserves) = (balances, transactions, new ReserveReader(balances, new LinePayments(transactions, store, balances, extra), store, extra));
        _extra = extra;
        FilePath = Path.Combine(Path.GetFullPath(folder), FileName);
        _timer = time.CreateTimer(_ => Follow(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        store.Written += BudgetChanged;
        balances.Written += BudgetChanged;
        transactions.Written += BudgetChanged;
        extra.Written += BudgetChanged;
    }

    public string FilePath { get; }

    public FollowState State
    {
        get
        {
            lock (_state)
                return _current;
        }
    }

    public string Local(DateTimeOffset moment)
    {
        var local = TimeZoneInfo.ConvertTime(moment, _time.LocalTimeZone);
        return $"{Dutch.Date(DateOnly.FromDateTime(local.DateTime))} at {local:HH\\:mm}";
    }

    public void BudgetChanged()
    {
        lock (_state)
        {
            _changes++;
            _current = _current with { BehindSince = _current.BehindSince ?? _time.GetUtcNow() };
            _timer.Change(Wait, Timeout.InfiniteTimeSpan);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_state)
        {
            _changes++;
            _current = _current with { BehindSince = _current.BehindSince ?? _time.GetUtcNow() };
        }

        Follow();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Follow();
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _store.Written -= BudgetChanged;
        _balances.Written -= BudgetChanged;
        _transactions.Written -= BudgetChanged;
        _extra.Written -= BudgetChanged;
        _timer.Dispose();
    }

    private void Follow()
    {
        lock (_writing)
        {
            var today = BudgetForms.Today(_time);
            long changes;
            lock (_state)
            {
                changes = _changes;
                if (changes == _written && _writtenFor == today)
                {
                    _timer.Change(NewDayCheck, Timeout.InfiniteTimeSpan);
                    return;
                }
            }

            try
            {
                Write(today);
                lock (_state)
                {
                    (_written, _writtenFor) = (changes, today);
                    var behind = _changes == changes ? null : _current.BehindSince;
                    _current = new FollowState(_time.GetUtcNow(), null, behind);
                    if (_changes == changes)
                        _timer.Change(NewDayCheck, Timeout.InfiniteTimeSpan);
                }
            }
            catch (Exception exception)
            {
                if (State.LastError is null)
                    _logger.LogError(exception, "The Excel file {File} could not be written", FilePath);

                lock (_state)
                {
                    _writtenFor = null;
                    _current = _current with
                    {
                        LastError = exception.Message,
                        BehindSince = _current.BehindSince ?? _time.GetUtcNow(),
                    };
                    _timer.Change(Retry, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    private void Write(DateOnly today)
    {
        var changes = _store.Changes();
        var lines = _store.Lines();
        var incomes = _store.Incomes();
        if (changes.Count == 0 && lines.Count == 0 && incomes.Count == 0)
            return;

        var titles = lines.ToDictionary(line => line.Id, line => string.Join(" / ",
            new[] { line.Owner == BudgetView.Joint ? StartSheet.JointWord : line.Owner, line.Group, line.Name, line.Part }.Where(text => text is not null)));
        var history = changes.OrderByDescending(change => change.Id)
            .Zip(BudgetForms.History(changes, _users, _time), (change, entry) => new SnapshotChange(entry.When, entry.Who,
                change.LineId is { } id ? titles.GetValueOrDefault(id) : null, entry.What, entry.Note))
            .ToList();

        Replace(new BudgetSnapshot(today, lines, incomes, history, Holdings(lines, today), Calculations(lines, today)));
    }

    private Dictionary<long, Calculation> Calculations(IReadOnlyList<BudgetLine> lines, DateOnly today) => lines
        .Select(line => (line.Id, Calculation: _store.CalculationOf(line.Id, today) as Calculation))
        .Where(line => line.Calculation is not null)
        .ToDictionary(line => line.Id, line => line.Calculation!);

    private Dictionary<long, ReserveHolding> Holdings(IReadOnlyList<BudgetLine> lines, DateOnly today)
    {
        var book = _reserves.Read();
        var first = book.Months.Of(today);
        var forDeposit = book.ForDeposit(lines, first);
        var byId = lines.ToDictionary(line => line.Id);
        return book.On(lines, today).ToDictionary(held => held.Key, held => new ReserveHolding(
            Cents(held.Value.Balance),
            byId[held.Key].Kind == LineKind.Reserve && forDeposit.TryGetValue(held.Key, out var before)
                ? Cents(before.Balance)
                : null,
            byId[held.Key].PerYear(first) != byId[held.Key].PerYear(today) ? byId[held.Key].PerYear(first) : null,
            byId[held.Key].Goal(first) != byId[held.Key].Goal(today) ? byId[held.Key].Goal(first) : null));
    }

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    private void Replace(BudgetSnapshot snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = $"{FilePath}.tmp";
        try
        {
            File.Delete(temporary);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            using (var stream = new FileStream(temporary, options))
                BudgetWorkbook.Write(stream, snapshot);

            File.Move(temporary, FilePath, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
