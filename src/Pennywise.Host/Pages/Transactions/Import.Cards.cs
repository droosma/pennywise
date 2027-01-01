using System.Globalization;
using Pennywise.Core;

namespace Pennywise.Host.Pages.Transactions;

public sealed partial class ImportModel
{
    private sealed record Card(IReadOnlyList<Upload> Uploads, IReadOnlyList<string> Numbers, long AccountId);

    public IReadOnlyList<CardForm> UnknownCards { get; private set; } = [];

    public IReadOnlyList<Account> CardAccounts { get; private set; } = [];

    private List<Upload> FindCards(List<Upload> uploads, List<CardForm> filled, bool adding)
    {
        var found = uploads.Where(upload => upload.Rows.Count > 0 && upload.Read!.CardNumbers is not null).ToList();
        if (found.Count == 0)
            return uploads;

        var groups = new List<(List<Upload> Uploads, HashSet<string> Numbers)>();
        foreach (var upload in found)
        {
            var numbers = upload.Read!.CardNumbers!;
            var joined = groups
                .Where(group => numbers.Count == 0 ? group.Numbers.Count == 0 : group.Numbers.Overlaps(numbers))
                .ToList();
            var group = (Uploads: joined.SelectMany(one => one.Uploads).Append(upload).ToList(),
                Numbers: joined.SelectMany(one => one.Numbers).Concat(numbers).ToHashSet());
            groups.RemoveAll(joined.Contains);
            groups.Add(group);
        }

        var known = store.CardNumbers();
        var accounts = store.Accounts();
        var asked = new List<CardForm>();
        var cards = new List<Card>();
        var refused = new List<Upload>();
        foreach (var (files, numbers) in groups)
        {
            var sorted = numbers.Order(StringComparer.Ordinal).ToList();
            var matched = sorted.Where(known.ContainsKey).Select(number => known[number]).Distinct().ToList();
            if (matched.Count > 1)
            {
                foreach (var file in files)
                {
                    var held = file.Read!.CardNumbers!;
                    if (held.Where(known.ContainsKey).Select(number => known[number]).Distinct().ToList() is [var one])
                        cards.Add(new Card([file], held, one));
                    else
                        refused.Add(file);
                }

                continue;
            }

            if (matched.Count == 1)
            {
                cards.Add(new Card(files, sorted, matched[0]));
                continue;
            }

            var key = string.Join(',', sorted);
            var form = filled.FirstOrDefault(form => (form.Key ?? "") == key);
            var problem = form?.Problem(users, accounts);
            if (form is null || problem is not null || !adding)
            {
                Message = problem ?? Message;
                asked.Add(form ?? Offer(key, files, accounts));
                continue;
            }

            long id;
            if (form.Account == CardForm.New)
                id = store.AddAccount(form.NewNumber(), form.Name.Trim(), AccountKind.CreditCard, form.Owner);
            else
                id = long.Parse(form.Account, CultureInfo.InvariantCulture);
            accounts = store.Accounts();
            cards.Add(new Card(files, sorted, id));
        }

        foreach (var card in cards)
            store.KeepCardNumbers(card.AccountId, card.Numbers);

        AskCards(asked, accounts);

        return uploads.Select(upload =>
        {
            if (refused.Contains(upload))
                return Refused(upload.FileName,
                    "The cards in this file belong to two accounts in Pennywise. Nothing is saved.");

            return cards.FirstOrDefault(card => card.Uploads.Contains(upload)) is { } card
                ? upload with
                {
                    Rows = upload.Rows
                        .Select(row => row with { Account = accounts.Single(account => account.Id == card.AccountId).Number })
                        .ToList(),
                }
                : upload;
        }).ToList();
    }

    private void AskCards(List<CardForm> forms, IReadOnlyList<Account> accounts)
    {
        UnknownCards = forms;
        if (forms.Count == 0)
            return;

        CardAccounts = accounts.Where(account => account.Kind == AccountKind.CreditCard).ToList();
        Owners = AccountForm.Owners(users);
    }

    private static CardForm Offer(string key, List<Upload> files, IReadOnlyList<Account> accounts)
    {
        var number = files.Select(upload => IngCardCsv.NumberInName(upload.FileName)).FirstOrDefault(found => found is not null);
        var shown = number ?? key.Split(',')[0];
        var cards = accounts.Where(account => account.Kind == AccountKind.CreditCard).ToList();
        var same = cards.FirstOrDefault(account => account.Number == number);
        return new CardForm
        {
            Key = key,
            Account = same is not null ? $"{same.Id}"
                : cards.Count == 0 ? CardForm.New
                : key.Length == 0 && cards is [var only] ? $"{only.Id}"
                : "",
            Number = same is null ? number : null,
            Name = shown.Length == 0 ? "" : $"Card {OwnAccounts.LastFour(shown)}",
            Owner = AccountForm.Joint,
        };
    }
}
