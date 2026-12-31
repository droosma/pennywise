using Pennywise.Core;

namespace Pennywise.Host;

public sealed record MoveRow(string Name, string? Word, string Amount, string? Url = null);

public sealed record MoveTable(string Head, IReadOnlyList<MoveRow> Rows, string Total, string TotalAmount);

public sealed record MoveNews(
    string Title, string Tone = "", string? Second = null, IReadOnlyList<MoveTable>? Why = null, NoticeLink? Link = null)
{
    public static MoveNews? Of(Move move) => move switch
    {
        Move.NeedsBalance ask => new MoveNews(
            $"What is on {Short(ask.Account.Name)} now?", "ask",
            Second: ask.KnownTo is { } date ? $"It is known up to {Dutch.Date(date)}." : null,
            Link: new NoticeLink("Type the balance", $"/rekeningen/saldi?rekening={ask.Account.Id}")),
        Move.Answer answer => Of(answer),
        _ => null,
    };

    private static MoveNews? Of(Move.Answer answer)
    {
        var name = Short(answer.Savings.Name);
        var back = answer.MayComeBack;
        var comeBack = back > 0 ? $"May come back from {name}: {Dutch.Euro(back)}" : null;
        var why = Tables(answer);
        if (answer.Missing > 0 && answer.Missing > back)
        {
            return new MoveNews($"{Dutch.Euro(answer.Missing)} is missing until the next deposit", "trouble", comeBack, why);
        }

        return answer.Net switch
        {
            > 0 => new MoveNews($"Can go to {name}: {Dutch.Euro(answer.Net)}", Why: why),
            < 0 => new MoveNews($"May come back from {name}: {Dutch.Euro(-answer.Net)}", Why: why),
            _ => null,
        };
    }

    private static List<MoveTable> Tables(Move.Answer answer)
    {
        var tables = new List<MoveTable>();
        var account = answer.Savings;
        if (answer.CanGo > 0 || answer.Missing > 0)
        {
            var rows = new List<MoveRow>
            {
                new("On the joint account", $"on {Dutch.Date(answer.BalanceDate)}", Dutch.Euro(answer.Balance), "/rekeningen"),
                new("Always stays there", null, Minus(answer.Stays), $"/transacties/rekeningen?change={answer.JointId}#account-{answer.JointId}"),
            };
            rows.AddRange(answer.ToCome.Select(bill => Row(bill, Minus(bill.Amount))));
            if (answer.CanGo > 0)
            {
                rows.AddRange(answer.Kept.Select(bill => new MoveRow(bill.Name,
                    $"paid {Dutch.Date(bill.Date)}, kept here after your move", Minus(bill.Amount),
                    $"/transacties?regel={bill.LineId}")));
            }

            if (answer.RoundedOff > 0)
            {
                rows.Add(new MoveRow("Rounded down to tens", null, Minus(answer.RoundedOff)));
            }

            tables.Add(new MoveTable($"Until the next deposit on {Dutch.Date(answer.NextDeposit)}", rows,
                answer.Missing > 0 ? "Missing" : "Can go",
                Dutch.Euro(answer.Missing > 0 ? answer.Missing : answer.CanGo)));
        }

        if (answer.ComeBack.Count > 0)
        {
            var rows = answer.ComeBack.Select(bill => Row(bill, Dutch.Euro(bill.Amount))).ToList();
            if (answer.BackNotThere > 0)
            {
                rows.Add(new MoveRow($"Not in {account.Name}", null, Minus(answer.BackNotThere),
                    $"/rekeningen?open={account.Id}#account-{account.Id}"));
            }

            tables.Add(new MoveTable("Paid from the joint account", rows, "May come back",
                Dutch.Euro(answer.MayComeBack)));
        }

        return tables;
    }

    private static MoveRow Row(MoveBill bill, string amount) =>
        new(bill.Name, Dutch.Date(bill.Date), amount, $"/transacties?regel={bill.LineId}");

    private static string Minus(decimal amount) => $"− {Dutch.Euro(amount)}";

    private static string Short(string name) => name.Length <= 30 ? name : $"{name[..29]}…";
}
