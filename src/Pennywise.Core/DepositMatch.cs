using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record PersonAccount(string Number, string Person);

public static partial class DepositMatch
{
    private const decimal NearShare = 0.10m;
    private const decimal AlikeByMonth = 0.10m;

    public static (string Person, DateOnly Month)? For(StoredTransaction payment, IReadOnlyList<StoredTransaction> sameParty,
        IReadOnlyList<Account> own, IReadOnlyList<PersonAccount> persons, Func<DateOnly, IReadOnlyList<Share>> shares,
        Func<DateOnly, IReadOnlyList<OwnCosts>> ownCosts, HouseholdMonths? months = null)
    {
        var row = payment.Transaction;
        var number = Account.Normalize(row.CounterAccount);
        if (!OnJoint(row) || row.Amount <= 0 || persons.FirstOrDefault(account => account.Number == number) is not { } from)
        {
            return null;
        }

        var month = MonthOf(row.Date, row.Description, months);
        var others = sameParty
            .Where(other => other.Id != payment.Id && other.Transaction.Amount > 0 && OnJoint(other.Transaction))
            .Select(other => (other.Transaction.Amount, Month: MonthOf(other.Transaction.Date, other.Transaction.Description, months)))
            .ToList();
        var share = shares(month).FirstOrDefault(share => share.Owner == from.Person)?.PerMonth ?? 0m;
        var together = row.Amount + others
            .Where(other => other.Month == month && Questions.AmountsAlike(
                Math.Min(other.Amount, row.Amount), Math.Max(other.Amount, row.Amount)))
            .Sum(other => other.Amount);

        var everyMonth = new[] { -2, -1, 0 }
            .Any(start => InARow(row.Amount, month, month.AddMonths(start), others));

        var costs = ownCosts(month).FirstOrDefault(costs => costs.Owner == from.Person);
        var nearShare = share > 0 && (Within(row.Amount, share, NearShare) || Within(together, share, NearShare));
        return nearShare || everyMonth || costs is not null && OwnCost(costs) ? (from.Person, month) : null;

        bool OwnCost(OwnCosts costs)
        {
            var total = share + costs.PerMonth;
            var second = others.Any(other => other.Month == month
                && (Within(other.Amount, share, NearShare) || Within(other.Amount, total, NearShare)));
            return Within(row.Amount, total, NearShare) || Within(together, total, NearShare)
                || costs.Lines.Any(line => Names(row.Description, line.Name))
                || second && costs.Lines.Select(line => line.PerMonth).Append(costs.PerMonth)
                    .Any(amount => Within(row.Amount, amount, NearShare));
        }

        bool OnJoint(BankTransaction received) => own.Any(account => account.Kind == AccountKind.Joint
            && Account.Normalize(account.Number) == Account.Normalize(received.Account));
    }

    private static bool InARow(decimal amount, DateOnly month, DateOnly first,
        IReadOnlyList<(decimal Amount, DateOnly Month)> others)
    {
        var rest = Enumerable.Range(0, 3).Select(first.AddMonths).Where(each => each != month).ToList();
        return others.Select(other => other.Amount).Append(amount)
            .Where(most => most >= amount && Fits(amount, most))
            .Any(most => rest.All(each => others.Any(other => other.Month == each && Fits(other.Amount, most))));

        static bool Fits(decimal one, decimal most) => one <= most && most - one <= most * AlikeByMonth;
    }

    public static DateOnly MonthOf(DateOnly date, string description, HouseholdMonths? months = null)
    {
        var usual = (months ?? HouseholdMonths.Calendar).OfDeposit(date);
        if (MonthName().Match(description) is not { Success: true } named)
        {
            return usual;
        }

        var month = int.Parse(named.Groups.Keys.Skip(1).First(key => named.Groups[key].Success)[1..]);
        return new[] { -1, 0, 1 }
            .Select(years => new DateOnly(usual.Year + years, month, 1))
            .OrderBy(candidate => Math.Abs((candidate.Year - usual.Year) * 12 + candidate.Month - usual.Month))
            .ThenByDescending(candidate => candidate)
            .First();
    }

    private static bool Names(string description, string line) => Regex.IsMatch(description,
        $@"(?<!\w){Regex.Escape(line)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool Within(decimal amount, decimal of, decimal fraction) => Math.Abs(amount - of) <= of * fraction;

    [GeneratedRegex(@"\b(?:(?<m1>januari|january)|(?<m2>februari|february)|(?<m3>maart|march)|(?<m4>april)|(?<m5>mei|may)|" +
        @"(?<m6>juni|june)|(?<m7>juli|july)|(?<m8>augustus|august)|(?<m9>september)|(?<m10>oktober|october)|" +
        @"(?<m11>november)|(?<m12>december))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MonthName();
}
