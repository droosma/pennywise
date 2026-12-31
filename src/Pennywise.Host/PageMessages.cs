using Pennywise.Core;

namespace Pennywise.Host;

public static class PageMessages
{
    private const string Deposits = "/budget/inleg";

    public static PageMessage Orders(IReadOnlyList<StandingOrder> orders, bool link = true)
    {
        var sameMonth = orders.Select(order => order.From.Month).Distinct().Count() == 1;
        var month = Dutch.Month(orders[0].From.Month);
        var title = orders.Count == 1
            ? $"{(orders[0].Amount == 0 ? "Stop" : "Change")} the standing order of {orders[0].Person} from {month}"
            : sameMonth ? $"Change {orders.Count} standing orders from {month}" : $"Change {orders.Count} standing orders";
        var rows = orders.Select(order => new NoticeRow(
            order.Person,
            [Dutch.Euro(order.Instead), order.Amount == 0 ? "nothing" : Dutch.Euro(order.Amount)],
            sameMonth ? null : $"from {Dutch.Month(order.From.Month)}")).ToList();

        return new PageMessage(title, Rows: new NoticeRows(rows, Head: ["Now", "New"]),
            Link: link ? new NoticeLink("See the deposits", Deposits) : null);
    }

    public static PageMessage Late(IReadOnlyList<DepositCell> late) => new(
        late.Count == 1
            ? $"The deposit of {late[0].Person} for {Dutch.Month(late[0].Month.Month)} is not received yet"
            : $"{late.Count} deposits are not received yet",
        Rows: late.Count == 1 ? null : new NoticeRows(
            late.Select(cell => new NoticeRow(cell.Person, [Dutch.MonthYear(cell.Month)])).ToList(),
            $"Who and when: {late.Count} deposits"),
        Link: new NoticeLink("See the deposits", Deposits),
        Tone: "trouble");

    public static PageMessage SetAside(IReadOnlyList<string> reserves) => new(
        reserves.Count == 1
            ? $"What is already set aside for {reserves[0]}?"
            : $"What is already set aside for {reserves.Count} reserves?",
        Rows: new NoticeRows(
            reserves.Select(name => new NoticeRow(name, [])).ToList(),
            BudgetForms.Count(reserves.Count, "reserve"),
            Note: reserves.Count == 1
                ? "It counts as full before the first payment."
                : "They count as full before the first payment."),
        Link: new NoticeLink("Fill in", "/instellingen"),
        Tone: "ask",
        Button: true);
}
