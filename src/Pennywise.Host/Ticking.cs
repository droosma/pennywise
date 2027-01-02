using System.Security.Cryptography;
using System.Text.Json;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Host.Pages.Transactions;

namespace Pennywise.Host;

public sealed record BarLine(LineChoice Choice, string Key, string? Person, int? Used);

public sealed record TickRow(
    string Value, long Out, long In, IReadOnlyList<string> Fits, long Group, int Size, bool Repeats, bool Rule, bool Kept,
    bool OnLine)
{
    public bool Checked { get; init; }
}

public sealed record TickDraft(
    Notice Notice, IReadOnlySet<long> Ticked, string? Line, bool Always, bool Every);

public sealed class TickDrafts : Kept<TickDraft>;

public sealed record TickBar(
    IReadOnlyDictionary<long, TickRow> Rows, IReadOnlyList<BarLine> Lines, Func<string, string> OwnerLabel, string Back,
    TickDraft? Draft);

public sealed class Ticking(
    TransactionStore store, BudgetStore budget, Users users, OpenQuestions open, OpenProposals proposed, BankNames names,
    TickDrafts drafts, RuleStore rules, Importer importer, ProposalStore proposals, SavedBatches batches,
    SavedNotices notices, AnswerUndo undo)
{
    public const string Outside = "outside";
    public const string SaveUrl = "/transacties?handler=Tick";
    private const string UndoUrl = "/transacties?handler=Undo";
    private const int MostNamed = 3;

    public static string Stamp(Payment payment) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payment.Parts)))[..12];

    public static string Value(Payment payment) => $"{payment.Id}:{Stamp(payment)}";

    public static string Ids(IEnumerable<long> ids) => string.Join(',', ids.Order());

    public TickBar Bar(IReadOnlyList<Payment> shown, string back, string? melding)
    {
        var draft = drafts.Find(melding);
        var payments = store.Payments();
        var accounts = store.Accounts();
        var lines = budget.Lines();
        var naming = names.Read();
        var date = shown.Count == 0 ? DateOnly.MinValue : shown.Min(payment => payment.Transaction.Date);
        var choices = ManyAnswers.Lines(lines, date);
        var used = store.LastUsedLines()
            .Select(id => choices.FirstOrDefault(choice => choice.LineIds.Contains(id)))
            .OfType<LineChoice>()
            .Distinct()
            .ToList();
        var owners = AccountForm.Owners(users);
        var bar = choices
            .OrderBy(choice => choice.Owner != BudgetView.Joint)
            .ThenBy(choice => choice.Owner)
            .ThenBy(choice => choice.Group)
            .ThenBy(choice => choice.Name)
            .Select(choice => new BarLine(choice, Ids(choice.LineIds),
                choice.Owner == BudgetView.Joint ? null : AccountForm.Label(owners, choice.Owner),
                used.IndexOf(choice) is var rank and >= 0 ? rank : null))
            .ToList();

        var ids = shown.Select(payment => payment.Id).ToHashSet();
        var groups = open.Group(open.Payments())
            .Where(question => question.Payments.Any(payment => ids.Contains(payment.Id)))
            .Select(question => (Question: question, Size: question.Payments.Count))
            .ToList();
        var grouped = groups.SelectMany(group => group.Question.Payments).Select(payment => payment.Id).ToHashSet();
        groups.AddRange(open
            .Group(shown.Where(payment => !grouped.Contains(payment.Id))
                .Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)))
            .Select(question => (question, 0)));

        var earlier = Core.Questions.Examples(payments, naming);
        var known = Suggestions.Of(payments);
        var thoughts = proposed.For(groups.Select(group => group.Question).ToList());
        var byId = shown.ToDictionary(payment => payment.Id);
        var rows = new Dictionary<long, TickRow>();
        foreach (var (question, size) in groups)
        {
            var fits = Fits.For(
                    question, lines, earlier, thoughts.GetValueOrDefault(Core.Questions.Key(question)), naming, accounts, known)
                .Select(fit => choices.FirstOrDefault(choice => fit.LineIds.All(choice.LineIds.Contains)))
                .OfType<LineChoice>()
                .Select(choice => Ids(choice.LineIds))
                .Distinct()
                .ToList();
            foreach (var member in question.Payments)
            {
                if (!byId.TryGetValue(member.Id, out var payment))
                    continue;

                var cents = (long)(payment.Transaction.Amount * 100);
                var kept = Ticks.Keeps(payment);
                rows[payment.Id] = new TickRow(Value(payment), Math.Max(-cents, 0), Math.Max(cents, 0), fits,
                    question.Latest.Id, size, size > 0 && ManyAnswers.Repeats(question), question.Conditions is not null,
                    kept, !kept && payment.Parts.Any(part => part.LineId is not null))
                {
                    Checked = draft?.Ticked.Contains(payment.Id) == true,
                };
            }
        }

        return new TickBar(rows, bar, owner => AccountForm.Label(owners, owner), back, draft);
    }

    private sealed record Submitted(long Id, string Stamp);

    public string Save(IFormCollection form, string userId)
    {
        var back = Local(form["terug"].ToString());
        var line = form["line"].ToString();
        var always = form["always"] == "true";
        var every = form["every"] == "true";
        var members = form["Chosen"].OfType<string>().ToList();
        var groups = form["Group"].OfType<string>().Select(value => value.Split('|')).ToList();
        var submitted = members.Concat(groups.SelectMany(group => group[0].Split(',')))
            .Select(Parse)
            .DistinctBy(one => one.Id)
            .ToList();
        var ticked = submitted.Select(one => one.Id).ToHashSet();

        string Refuse(string message) => With(back, drafts.Add(
            new TickDraft(Notice.Refused([message]) with { Stays = true }, ticked, line, always, every)));

        if (submitted.Count == 0)
            return Refuse("Tick at least one payment. Nothing is saved.");
        if (form["event"] == "true")
            return $"/transacties/gebeurtenis?payments={string.Join(',', ticked.Order())}";
        if (string.IsNullOrEmpty(line))
            return Refuse("Choose a budget line. Nothing is saved.");

        var naming = names.Read();
        var payments = store.Payments().ToDictionary(payment => payment.Id);
        string Named(IEnumerable<Payment> some)
        {
            var titles = some.Select(payment => naming.Of(payment.Transaction).Title).Distinct().ToList();
            return titles.Count > MostNamed
                ? $"{string.Join(", ", titles.Take(MostNamed))} and {titles.Count - MostNamed} more"
                : string.Join(", ", titles);
        }

        var seen = new List<Payment>();
        var moved = new List<Payment>();
        foreach (var (id, stamp) in submitted)
        {
            if (payments.GetValueOrDefault(id) is not { } payment)
                continue;

            (Ticking.Stamp(payment) == stamp ? seen : moved).Add(payment);
        }

        var questions = open.Group(open.Payments());
        foreach (var group in groups)
        {
            var ids = group[0].Split(',').Select(value => Parse(value).Id).ToHashSet();
            if (moved.Any(payment => ids.Contains(payment.Id)) || group.Length < 2 || !int.TryParse(group[1], out var size))
                continue;

            if (questions.FirstOrDefault(question => question.Payments.Any(payment => ids.Contains(payment.Id))) is { } now
                && now.Payments.Count > size)
            {
                return Refuse($"{Named(seen.Where(payment => ids.Contains(payment.Id)))}: " +
                    "changed since this page was opened. Nothing is saved.");
            }
        }

        var already = moved.Count == 0 ? null : Moved(Named(moved), moved);
        var kept = seen.Where(Ticks.Keeps).ToList();
        var taken = seen.Where(payment => !Ticks.Keeps(payment)).ToList();
        if (taken.Count == 0)
        {
            return Refuse(already is not null ? $"{already}. Nothing is saved."
                : "Each ticked payment keeps what it has. Nothing is saved.");
        }

        var lines = budget.Lines();
        var lineIds = line == Ticking.Outside ? [] : line.Split(',')
            .Select(id => long.TryParse(id, out var number) ? number : 0).ToList();
        var answers = new List<ManyAnswer>();
        var grouped = Ticks.Groups(
            taken.Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)).ToList(),
            questions, always && every, payments.Values.Select(payment => payment.Transaction));
        foreach (var question in grouped)
        {
            if (line == Ticking.Outside)
                answers.Add(ManyAnswers.Outside(question));
            else if (ManyAnswers.OnLines(question, lineIds, lines) is { } answer)
                answers.Add(answer);
            else
                return Refuse(
                    $"This budget line cannot take {naming.Of(question.Latest.Transaction).Title}: " +
                    "it had stopped on the date of the payment. Nothing is saved.");
        }

        var made = ManyAnswers.WithRules(answers, always, every)
            .Where(one => one.Rule is not null)
            .Select(one => (one.Rule!, (IReadOnlyList<long>)one.Answers.Select(answer => answer.TransactionId).ToList()))
            .ToList();
        var result = store.PlaceTicked(
            answers.SelectMany(answer => answer.Placements)
                .Select(placement => (payments[placement.TransactionId], placement.Placement))
                .ToList(),
            made, userId);
        if (result.Changed.Count == 0)
            return Refuse("Each ticked payment changed in another window. Nothing is saved.");

        var answered = result.Changed.Select(one => one.Id).ToHashSet();
        var untouched = taken.Where(payment => !answered.Contains(payment.Id)).ToList();
        var done = new List<string>
        {
            $"{AnswerPageModel.Count(answered.Count)} {(line == Ticking.Outside
                ? "not in the budget"
                : $"on {Choice(lines, lineIds, answers)}")}.",
        };
        foreach (var answer in answers)
            proposals.Forget(Core.Questions.Key(answer.Question));

        var others = new List<Payment>();
        if (result.Rules.Count > 0)
        {
            var placed = importer.PlaceUnplaced().Keys.ToHashSet();
            done.Add(result.Rules.Count == 1 ? "1 rule from now on." : $"{result.Rules.Count} rules from now on.");
            others = store.Payments().Where(payment => placed.Contains(payment.Id)).ToList();
            if (others.Count > 0)
                done.Add($"Also placed by these rules: {AnswerPageModel.Count(others.Count)}.");
            if (Contradicted(answers, made.Select(one => one.Item1).ToList()))
                done.Add("Another rule says something else: Pennywise asks this again next time.");
        }

        if (result.Paired.Count > 0)
            done.Add($"Also changed with it: {AnswerPageModel.Count(result.Paired.Count)}.");
        if (kept.Count > 0)
            done.Add($"Left out, {(kept.Count == 1 ? "it keeps what it has" : "they keep what they have")}: {AnswerPageModel.Count(kept.Count)}.");
        if (already is not null)
            done.Add($"{already}, left out.");
        if (untouched.Count > 0)
            done.Add($"{Named(untouched)}: changed in another window, left out.");

        var current = store.Payments().ToDictionary(payment => payment.Id);
        var key = batches.Add(new SavedBatch(
            result.Changed.Select(one => one with { After = current[one.Id].Parts }).Concat(result.Paired).ToList(),
            others, result.Rules));
        var melding = notices.Add(new Notice(done)
        {
            Stays = true,
            Undo = new PostedUndo(UndoUrl,
                new Dictionary<string, string> { ["key"] = key, ["terug"] = back }),
        });

        return $"{With(back, melding)}{Anchor(back, form["rij"].ToString(), ticked, questions)}";
    }

    public string Accept(IFormCollection form, string userId)
    {
        var back = Local(form["terug"].ToString());
        var chosen = form["Accept"].OfType<string>()
            .Select(value => value.Split('|'))
            .Where(value => value.Length == 3)
            .Select(value => (
                Payments: value[0].Split(',').Select(Parse).ToList(),
                Size: int.TryParse(value[1], out var size) ? size : 0,
                Lines: value[2].Split(',').Select(id => long.TryParse(id, out var number) ? number : 0).ToList()))
            .ToList();

        string Refuse(string message) => With(back, notices.Add(Notice.Refused([message]) with { Stays = true }));

        if (chosen.Count == 0)
            return Refuse("Tick at least one suggestion. Nothing is saved.");

        var naming = names.Read();
        var payments = store.Payments().ToDictionary(payment => payment.Id);
        var lines = budget.Lines();
        var questions = open.Group(open.Payments());
        var answers = new List<ManyAnswer>();
        var done = new List<string>();
        var left = new List<string>();
        foreach (var (submitted, size, lineIds) in chosen)
        {
            var known = submitted.Where(one => payments.ContainsKey(one.Id)).Select(one => payments[one.Id]).ToList();
            if (known.Count == 0)
                continue;

            var ids = known.Select(payment => payment.Id).ToHashSet();
            var now = questions.FirstOrDefault(question => question.Payments.Any(payment => ids.Contains(payment.Id)));
            var latest = known[0].Transaction;
            var title = now?.Title(naming)
                ?? (ShopName.Of(latest) is { } shop ? ShopName.Shown(latest.CounterName, shop) : naming.Of(latest).Title);
            if (known.Count != submitted.Count || submitted.Any(one => Stamp(payments[one.Id]) != one.Stamp))
            {
                left.Add($"{title}: already answered in another window, left out.");
                continue;
            }

            if (now is null || now.Payments.Count > size)
            {
                left.Add($"{title}: changed since this page was opened, left out.");
                continue;
            }

            var question = now with
            {
                Payments = now.Payments.Where(payment => ids.Contains(payment.Id)).ToList(),
                Conditions = null,
            };
            if (question.Payments.Count == 0 || ManyAnswers.OnLines(question, lineIds, lines) is not { } answer)
            {
                left.Add($"{title}: this budget line cannot take it, left out.");
                continue;
            }

            answers.Add(answer);
            done.Add($"{title}: {AnswerPageModel.Count(answer.Placements.Count)} on {Choice(lines, lineIds, [answer])}.");
        }

        if (answers.Count == 0)
            return Refuse($"{string.Join(' ', left)} Nothing is saved.".TrimStart());

        var result = store.PlaceTicked(
            answers.SelectMany(answer => answer.Placements)
                .Select(placement => (payments[placement.TransactionId], placement.Placement))
                .ToList(),
            [], userId);
        if (result.Changed.Count == 0)
            return Refuse("Each of these payments changed in another window. Nothing is saved.");

        foreach (var answer in answers)
            proposals.Forget(Core.Questions.Key(answer.Question));

        var placed = result.Changed.Count;
        var said = done.Count > MostNamed
            ? [$"{AnswerPageModel.Count(placed)} placed from {done.Count} suggestions."]
            : done;
        said.AddRange(left);
        var current = store.Payments().ToDictionary(payment => payment.Id);
        var key = batches.Add(new SavedBatch(
            result.Changed.Select(one => one with { After = current[one.Id].Parts }).Concat(result.Paired).ToList(),
            [], result.Rules));
        var melding = notices.Add(new Notice(said)
        {
            Stays = true,
            Undo = new PostedUndo(UndoUrl, new Dictionary<string, string> { ["key"] = key, ["terug"] = back }),
        });

        return $"{With(back, melding)}#saved";
    }

    public string Undo(string? key, string back)
    {
        var (done, text) = batches.Find(key) is { } saved
            ? undo.Undo(key!, saved)
            : (false, ["This answer can no longer be undone here. Nothing is changed."]);
        return With(back, notices.Add((done ? new Notice(text) : Notice.Refused(text)) with { Stays = true }));
    }

    private string Anchor(string back, string rows, IReadOnlySet<long> ticked, IReadOnlyList<Question> before)
    {
        if (!back.Contains("toon=te-doen", StringComparison.Ordinal))
            return ticked.Count == 0 ? "" : $"#r{ticked.First()}";

        var order = rows.Split(',')
            .Select(id => long.TryParse(id, out var number) ? number : 0)
            .ToList();
        var first = order.FindIndex(id => before.Any(question => question.Latest.Id == id
            && question.Payments.Any(payment => ticked.Contains(payment.Id))));
        var left = open.Group(open.Payments()).Select(question => question.Latest.Id).ToHashSet();
        var next = first <= 0 ? 0 : order.Skip(first).FirstOrDefault(left.Contains) is var after and > 0
            ? after
            : order.Take(first).LastOrDefault(left.Contains);
        return next == 0 ? "" : $"#g{next}";
    }

    private bool Contradicted(IReadOnlyList<ManyAnswer> answers, IReadOnlyList<Rule> made)
    {
        var own = store.Accounts();
        var known = rules.All();
        return answers
            .Where(answer => answer.Question.Conditions is { } conditions
                && made.Any(rule => Core.Rules.SameConditions(rule, conditions)))
            .Any(answer => answer.Question.Payments.Any(payment =>
                Core.Rules.Match(payment.Transaction, own, known) != answer.Target));
    }

    private static string Choice(IReadOnlyList<BudgetLine> lines, List<long> ids, IReadOnlyList<ManyAnswer> answers)
    {
        var choice = ManyAnswers.Lines(lines, answers.Max(answer => answer.Question.Latest.Transaction.Date))
            .FirstOrDefault(choice => ids.Any(choice.LineIds.Contains));
        if (choice is null)
            return AccountWords.Lines(ids, lines);

        return choice.Owner == BudgetView.Joint ? choice.Name : $"{choice.Owner}: {choice.Name}";
    }

    private string Moved(string named, IReadOnlyList<Payment> moved) =>
        moved.Any(payment => payment.Parts.Count > 0)
            ? $"{named}: already answered in another window"
            : $"{named}: changed since this page was opened";

    private static string Local(string back) =>
        back.StartsWith('/') && !back.StartsWith("//", StringComparison.Ordinal) && !back.StartsWith("/\\", StringComparison.Ordinal)
            ? back
            : "/transacties?toon=te-doen";

    private static string With(string back, string melding) =>
        $"{back}{(back.Contains('?') ? '&' : '?')}melding={melding}";

    private static Submitted Parse(string value)
    {
        var parts = value.Split(':');
        return new Submitted(long.TryParse(parts[0], out var id) ? id : 0, parts.Length > 1 ? parts[1] : "");
    }
}
