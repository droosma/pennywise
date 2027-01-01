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
        "Not received yet: " + string.Join("; ", late.GroupBy(cell => cell.Month).OrderBy(month => month.Key).Select(month =>
            $"{AccountWords.And(month.Select(cell => cell.Person).ToList())}, {Dutch.Month(month.Key.Month)}")),
        Link: new NoticeLink("See the deposits", Deposits),
        Tone: "trouble",
        Line: true);

    public static Shown OrdersAndReasons(IReadOnlyList<StandingOrder> orders, DepositNews news) =>
        new("/Pages/Shared/_Orders.cshtml", new OrderNews(Orders(orders), news));

    public static bool Together(IReadOnlyList<StandingOrder> orders, DepositNews news, IReadOnlySet<string> paying) =>
        orders.Any(order => order.From.Month == news.Month.Month && order.From.Year == news.Month.Year)
        && news.Rows.Where(row => row.Difference != 0).All(row =>
            paying.Contains(row.Name) || orders.Any(order => order.Person == row.Name));

    public static PageMessage NoIncome(IReadOnlyList<string> persons) => new(
        persons.Count == 1 ? $"{persons[0]} has no income yet" : $"{persons.Count} persons have no income yet",
        Rows: persons.Count == 1 ? null : new NoticeRows(
            persons.Select(person => new NoticeRow(person, [])).ToList(),
            BudgetForms.Count(persons.Count, "person")),
        Link: new NoticeLink(
            "Enter the income",
            persons.Count == 1 ? $"/budget/inkomen?van={Uri.EscapeDataString(persons[0])}" : "/budget/inkomen"),
        Tone: "ask");

    public static PageMessage SetAside(IReadOnlyList<string> reserves, string url) => new(
        reserves.Count == 1
            ? $"What is already set aside for {reserves[0]}?"
            : $"What is already set aside for {reserves.Count} reserves?",
        Rows: new NoticeRows(
            reserves.Select(name => new NoticeRow(name, [])).ToList(),
            BudgetForms.Count(reserves.Count, "reserve"),
            Note: reserves.Count == 1
                ? "It counts as full before the first payment."
                : "They count as full before the first payment."),
        Link: new NoticeLink("Fill in", url),
        Tone: "ask",
        Button: true);
}
