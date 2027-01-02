using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record EventRow(long Id, string Name, DateOnly Date, decimal Amount, string Account, string? From,
    string? Why, bool Ticked);

public sealed record LineOption(long Id, string Name);

public sealed record PutIn(string Who, decimal Amount);

[ExpiredForm]
public sealed class EventModel(
    TransactionStore store, SettlementStore settlements, TogetherProposals proposals, BudgetStore budget, Users users,
    BankNames names, SavedNotices notices, EventUndos undos) : PageModel
{
    private const string Address = "/transacties/gebeurtenis";
    private const int MostSuggested = 3;
    private const string Other = "other";

    public long? Id { get; private set; }

    public bool Empty { get; private set; }

    public string Name { get; private set; } = "";

    public string Where { get; private set; } = "";

    public IReadOnlyList<EventRow> Costs { get; private set; } = [];

    public IReadOnlyList<EventRow> CameIn { get; private set; } = [];

    public IReadOnlyList<EventRow> Near { get; private set; } = [];

    public IReadOnlyList<(string Name, DateOnly Date, string Why)> Refused { get; private set; } = [];

    public EventSums Sums { get; private set; } = new(0m, 0m);

    public IReadOnlyList<PutIn> PutIns { get; private set; } = [];

    public bool KeepLeftOver { get; private set; }

    public long? Line { get; private set; }

    public IReadOnlyList<LineOption> Suggested { get; private set; } = [];

    public IReadOnlyList<LineOption> AllLines { get; private set; } = [];

    public bool Adding { get; private set; }

    public IReadOnlyList<long> Asked { get; private set; } = [];

    public IReadOnlyList<long> Members { get; private set; } = [];

    public Notice? Notice { get; private set; }

    public string? LineName { get; private set; }

    public IActionResult OnGet(long? id, string? payments, string? melding, string? fout, bool add)
    {
        Notice = fout == "verlopen" ? Host.Notice.Expired : notices.Find(melding);
        Adding = add;
        return Load(id, Ids(payments), null, null);
    }

    public IActionResult OnPost(long? id, string? name, long[] payment, string? line, long? other, bool keep,
        string? offered, string? members)
    {
        var before = id is { } known ? store.Events().SingleOrDefault(one => one.Id == known) : null;
        var radio = long.TryParse(line, out var number) ? number : (long?)null;
        var chosen = other is { } picked && (radio is null || picked != before?.LineId) ? picked : radio;
        if (line == Other)
            chosen = other;
        var called = before?.Name ?? name ?? "";
        var opened = Ids(members);
        if (before is not null && !opened.Order().SequenceEqual(before.Members.Order()))
        {
            Notice = Host.Notice.Refused(
                ["The event changed after you opened this page, so nothing is saved. Check it and save again."])
                with
            { Stays = true };
            Name = called;
            KeepLeftOver = keep;
            var ticked = payment.Concat(before.Members.Except(opened)).Except(opened.Except(before.Members)).ToHashSet();
            return Load(id, payment.Concat(Ids(offered)).Distinct().ToList(), ticked, chosen);
        }

        EventChange change;
        try
        {
            change = store.SaveEvent(id, called, chosen ?? 0, keep, payment, UserId);
        }
        catch (InvalidOperationException refused)
        {
            Notice = Host.Notice.Refused([refused.Message]) with { Stays = true };
            Name = called;
            KeepLeftOver = keep;
            return Load(id, payment.Concat(Ids(offered)).Distinct().ToList(), payment.ToHashSet(), chosen);
        }

        var left = Ids(offered).Concat(before?.Members ?? []).Except(payment).Distinct()
            .Select(member => Core.Events.MoreKey(change.Id, member))
            .ToList();
        settlements.Decline(left, UserId);
        return Redirect($"{Address}/{change.Id}?melding={Saved(change, left)}");
    }

    public IActionResult OnPostName(long id, string? name)
    {
        if (store.Events().SingleOrDefault(one => one.Id == id) is not { } known)
            return Missing();

        try
        {
            var change = store.SaveEvent(id, name ?? "", known.LineId, known.KeepLeftOver, known.Members, UserId);
            return Redirect($"{Address}/{id}?melding={Noted($"Saved. It is now called {change.After!.Name}.", change, [])}");
        }
        catch (InvalidOperationException refused)
        {
            return Redirect($"{Address}/{id}?melding={notices.Add(Host.Notice.Refused([refused.Message]))}");
        }
    }

    public IActionResult OnPostApart(long id)
    {
        if (store.TakeApart(id) is not { } change)
            return Missing();

        var melding = Noted(
            $"{change.Before!.Name} is taken apart. Each payment has what it had.", change, []);
        return Redirect($"/transacties?melding={melding}");
    }

    public IActionResult OnPostUndo(string? key)
    {
        if (undos.Find(key) is not { } kept || !store.UndoEvent(kept.Change, UserId))
        {
            var refused = Host.Notice.Refused(["This can no longer be undone here. Nothing is changed."]);
            return Redirect($"/transacties?melding={notices.Add(refused)}");
        }

        undos.Remove(key!);
        settlements.Allow(kept.Declined);
        var melding = notices.Add(new Notice(["Undone."]));
        return Redirect(kept.Change.Before is null
            ? $"/transacties?melding={melding}"
            : $"{Address}/{kept.Change.Id}?melding={melding}");
    }

    private string UserId => CurrentUser.From(User)!.Id;

    private string Saved(EventChange change, IReadOnlyList<string> declined)
    {
        var after = change.After!;
        var members = store.Payments().Where(one => after.Members.Contains(one.Id)).ToList();
        var sums = EventSums.Of(members);
        var line = budget.Lines().Single(one => one.Id == after.LineId);
        var counted = sums.OnLine(after.KeepLeftOver) switch
        {
            > 0m and var rest => $"{Dutch.Euro(rest)} counts on {line.Name}.",
            < 0m and var more => $"{Dutch.Euro(-more)} lowers {line.Name}.",
            _ => sums.Rest < 0 ? $"{Dutch.Euro(-sums.Rest)} is left over." : "Nothing is left for the budget.",
        };
        return Noted($"Saved. {after.Name}: {counted}", change, declined);
    }

    private string Noted(string text, EventChange change, IReadOnlyList<string> declined) =>
        notices.Add(new Notice([text])
        {
            Stays = true,
            Undo = new PostedUndo($"{Address}?handler=Undo",
                new Dictionary<string, string> { ["key"] = undos.Add(new EventUndo(change, declined)) }),
        });

    private IActionResult Load(long? id, IReadOnlyList<long> asked, IReadOnlySet<long>? ticked, long? chosen)
    {
        var input = proposals.Input();
        var known = id is { } wanted ? input.Events.SingleOrDefault(one => one.Id == wanted) : null;
        if (id is not null && known is null)
            return Missing();

        Id = known?.Id;
        Asked = asked;
        Members = known?.Members ?? [];
        var byId = input.Payments.ToDictionary(one => one.Id);
        var ids = (known?.Members ?? []).Concat(asked).Distinct().Where(byId.ContainsKey).ToList();
        if (ids.Count == 0)
        {
            Empty = true;
            return Page();
        }

        var refusals = ids.Select(one => (Payment: byId[one],
                Why: Core.Events.Refusal(byId[one], input.Accounts, input.Settled, Id)))
            .ToList();
        var members = refusals.Where(one => one.Why is null).Select(one => one.Payment)
            .OrderBy(one => one.Transaction.Date).ThenBy(one => one.Id).ToList();
        var near = Core.Events.Near(input, members, Id);
        var naming = names.Read();
        var accounts = input.Accounts.ToDictionary(account => account.Id, account => account.Name);
        var stored = store.StoredPayments().ToDictionary(one => one.Id);
        var lines = budget.Lines();
        var words = new PlacementWords(lines, input.Accounts, AccountForm.Owners(users), naming);

        EventRow Row(Payment one, string? why, bool on)
        {
            var parts = stored[one.Id].Parts;
            var from = parts.Count == 0 ? null
                : parts.Count > 1 ? $"now in {parts.Count} parts"
                : $"now: {words.BelongsPersonFirst(parts[0])}";
            return new EventRow(one.Id, naming.Of(one.Transaction).Title, one.Transaction.Date, one.Transaction.Amount,
                accounts[one.AccountId], from, why, on);
        }

        var rows = members.Select(one => Row(one, null, ticked?.Contains(one.Id) ?? true)).ToList();
        Costs = rows.Where(row => row.Amount < 0).ToList();
        CameIn = rows.Where(row => row.Amount >= 0).ToList();
        Near = near.Where(one => Core.Events.Refusal(one.Payment, input.Accounts, input.Settled, Id) is null)
            .Select(one => Row(one.Payment, one.Why, ticked?.Contains(one.Payment.Id) ?? false))
            .ToList();
        Refused = refusals.Where(one => one.Why is not null).Select(one => (one.Payment, Why: one.Why!))
            .Concat(near
                .Select(one => (one.Payment,
                    Why: Core.Events.Refusal(one.Payment, input.Accounts, input.Settled, Id)))
                .Where(one => one.Why is not null)
                .Select(one => (one.Payment, Why: one.Why!)))
            .DistinctBy(one => one.Payment.Id)
            .Select(one => (naming.Of(one.Payment.Transaction).Title, one.Payment.Transaction.Date, one.Why))
            .ToList();

        var chosenMembers = members.Where(one => ticked?.Contains(one.Id) ?? true).ToList();
        Sums = EventSums.Of(chosenMembers);
        var household = Core.Events.Household(input.Accounts);
        PutIns = chosenMembers.Where(one => one.Transaction.Amount > 0)
            .GroupBy(one => Core.Events.From(one, household, input) ?? naming.Of(one.Transaction).Title)
            .Select(one => new PutIn(one.Key, one.Sum(payment => payment.Transaction.Amount)))
            .OrderByDescending(one => one.Amount)
            .ToList();

        if (known is not null)
        {
            Name = ticked is null ? known.Name : Name;
            KeepLeftOver = ticked is null ? known.KeepLeftOver : KeepLeftOver;
        }

        Line = chosen ?? known?.LineId;
        LineName = known is null ? null : lines.Single(one => one.Id == known.LineId).Name;
        var date = members.Where(one => one.Transaction.Amount < 0).Select(one => one.Transaction.Date)
            .DefaultIfEmpty(DateOnly.MinValue).Max();
        var running = words.Lines.Where(one => !(date >= one.StoppedFrom) || one.Id == Line).ToList();
        AllLines = running.Select(one => new LineOption(one.Id, words.PersonFirst(one.Id))).ToList();
        var mostly = members.SelectMany(one => stored[one.Id].Parts).Select(part => part.LineId).OfType<long>()
            .GroupBy(one => one).OrderByDescending(one => one.Count()).Select(one => one.Key).Take(1);
        Suggested = (Line is { } current ? new[] { current } : [])
            .Concat(running.Where(one => IsHoliday(one.Name)).Select(one => one.Id))
            .Concat(mostly)
            .Distinct()
            .Select(one => running.FirstOrDefault(line => line.Id == one))
            .OfType<BudgetLine>()
            .Select(one => new LineOption(one.Id,
                words.Person(one) is { } person ? $"{person}: {words.Named(one)}" : words.Named(one)))
            .Take(MostSuggested)
            .ToList();

        var used = members.Select(one => accounts[one.AccountId]).Distinct().ToList();
        var first = members.Count == 0 ? (DateOnly?)null : members[0].Transaction.Date;
        Where = first is { } start
            ? $"{string.Join(" and ", used)}, {Dutch.Date(start)} – {Dutch.Date(members[^1].Transaction.Date)}"
            : "";
        return Page();
    }

    private static bool IsHoliday(string name) =>
        new[] { "holiday", "vakantie", "trip", "travel" }.Any(word => name.StartsWith(word, StringComparison.OrdinalIgnoreCase));

    private static List<long> Ids(string? payments) => (payments ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(value => long.TryParse(value, out var id) ? id : 0)
        .Where(id => id > 0)
        .ToList();

    private ContentResult Missing() => new()
    {
        StatusCode = StatusCodes.Status404NotFound,
        ContentType = "text/plain; charset=utf-8",
        Content = "This event does not exist.",
    };
}
