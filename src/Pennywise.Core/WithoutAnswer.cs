namespace Pennywise.Core;

public sealed record OwnPlace(Placement Placement, long? RuleId = null, bool ByPurpose = false);

public sealed class WithoutAnswer(
    IReadOnlyList<Account> accounts, IReadOnlyList<Rule> rules, IReadOnlyList<BudgetLine> lines,
    IReadOnlyList<BillParts> bills, HouseholdMonths months, IReadOnlyList<AccountPurpose> purposes, long? billsAccount)
{
    private readonly Dictionary<string, long> _lineOfAccount = AccountPurposes.Active(purposes, accounts, billsAccount)
        .Where(purpose => purpose is { Shops: ShopsAnswer.All, LineIds.Count: 1 })
        .ToDictionary(
            purpose => Account.Normalize(accounts.Single(account => account.Id == purpose.AccountId).Number),
            purpose => purpose.LineIds[0]);

    public OwnPlace? Place(BankTransaction transaction)
    {
        if (IngCardCsv.IsRepayment(transaction))
            return null;
        if (Rules.Place(transaction, accounts, rules, lines, bills, months) is var (placement, ruleId))
            return new OwnPlace(placement, ruleId);

        return Rules.Match(transaction, accounts, rules) is null
            && _lineOfAccount.TryGetValue(Account.Normalize(transaction.Account), out var line)
            && Rules.Running([line], lines, transaction.Date) is not null
                ? new OwnPlace(new Placement.OnLines([(line, transaction.Amount)]), ByPurpose: true)
                : null;
    }
}
