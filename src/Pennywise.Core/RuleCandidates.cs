namespace Pennywise.Core;

public static partial class Rules
{
    internal sealed class Candidates(IReadOnlyList<OpenPayment> payments)
    {
        private const int Piece = 3;

        private Dictionary<string, List<int>>? _accounts;
        private Dictionary<string, List<int>>? _creditors;
        private Dictionary<string, List<int>>? _mandates;
        private Dictionary<long, List<int>>? _pieces;
        private (string Name, string Description)[]? _texts;

        public IEnumerable<OpenPayment> MayFit(Rule rule)
        {
            List<int>? fewest = null;

            void Narrow(List<int>? found)
            {
                found ??= [];
                if (fewest is null || found.Count < fewest.Count)
                    fewest = found;
            }

            if (Optional(rule.CounterAccount) is { } counter)
            {
                _accounts ??= By(payment => AccountNumber(payment.CounterAccount));
                Narrow(_accounts.GetValueOrDefault(AccountNumber(counter)));
            }

            if (Optional(rule.CreditorId) is { } creditor)
            {
                _creditors ??= By(payment => payment.CreditorId ?? "");
                Narrow(_creditors.GetValueOrDefault(creditor));
            }

            if (Optional(rule.Mandate) is { } mandate)
            {
                _mandates ??= By(payment => payment.Mandate ?? "");
                Narrow(_mandates.GetValueOrDefault(mandate));
            }

            var text = Stable(Optional(rule.TextContains) ?? "");
            if (text.Length >= Piece)
            {
                _pieces ??= Pieces();
                for (var start = 0; start + Piece <= text.Length; start++)
                    Narrow(_pieces.GetValueOrDefault(At(text, start)));
            }

            var narrowed = fewest is null ? Enumerable.Range(0, payments.Count) : fewest;
            if (text.Length > 0)
            {
                var texts = Texts();
                narrowed = narrowed.Where(index =>
                    texts[index].Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || texts[index].Description.Contains(text, StringComparison.OrdinalIgnoreCase));
            }

            return narrowed.Select(index => payments[index]);
        }

        private Dictionary<string, List<int>> By(Func<BankTransaction, string> field) =>
            Enumerable.Range(0, payments.Count)
                .GroupBy(index => field(payments[index].Transaction), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        private (string Name, string Description)[] Texts() => _texts ??= payments
            .Select(payment => (Stable(payment.Transaction.CounterName), Stable(payment.Transaction.Description)))
            .ToArray();

        private Dictionary<long, List<int>> Pieces()
        {
            var pieces = new Dictionary<long, List<int>>();
            var texts = Texts();
            for (var index = 0; index < texts.Length; index++)
            {
                foreach (var text in new[] { texts[index].Name, texts[index].Description })
                {
                    for (var start = 0; start + Piece <= text.Length; start++)
                    {
                        var piece = At(text, start);
                        if (!pieces.TryGetValue(piece, out var holding))
                            pieces[piece] = holding = [];
                        if (holding.Count == 0 || holding[^1] != index)
                            holding.Add(index);
                    }
                }
            }

            return pieces;
        }

        private static long At(string text, int start) =>
            ((long)char.ToUpperInvariant(text[start]) << 32)
            | ((long)char.ToUpperInvariant(text[start + 1]) << 16)
            | char.ToUpperInvariant(text[start + 2]);
    }
}
