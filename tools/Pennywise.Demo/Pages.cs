using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Demo;

public static class Pages
{
    public static IReadOnlyList<string> Of(string folder)
    {
        var database = new Database(folder);
        var lines = new BudgetStore(database, TimeProvider.System).Lines();
        var payments = new TransactionStore(database).Payments();
        var store = new TransactionStore(database);
        var spending = store.Purposes()[0];
        var reserve = lines.First(line => line.Kind == LineKind.Reserve && line.Owner == BudgetView.Joint).Id;
        var car = lines.Single(line => line.Name == "Car costs").Id;
        var line = lines.First(line => line.Name == "Internet and TV").Id;
        var energy = lines.Single(line => line.Name == "Power and gas").Id;
        var scenario = new ScenarioStore(database, TimeProvider.System).All()[0].Id;
        var package = payments.Last(payment => payment.Parts.Count == 3).Id;
        var open = payments.Last(payment => payment.Parts.Count == 0
            && payment.Transaction.CounterName == "Voorbeeld Hardware store").Id;

        var bills = store.Accounts().Single(account => account.Kind == AccountKind.Bills).Id;

        var year = payments.Max(payment => payment.Transaction.Date).Year;

        return
        [
            "/",
            "/budget",
            "/budget?van=joint",
            "/budget?van=Sam",
            "/budget?van=Noor",
            "/budget/regel",
            $"/budget/regel/{line}",
            $"/budget/regel/{spending.LineIds[0]}",
            $"/budget/regel/{car}/berekening",
            $"/budget/regel/{energy}/berekening",
            "/budget/meters",
            "/budget/inkomen",
            "/budget/bijwerken",
            "/budget/geschiedenis",
            $"/budget/inleg?jaar={year}",
            "/budget/start",
            "/transacties",
            "/transacties/tijdlijn",
            "/transacties/inlezen",
            "/transacties/rekeningen",
            "/transacties/rekeningen?stays=true",
            $"/transacties/rekeningen?look={spending.AccountId}",
            "/transacties/eigen-rekeningen",
            "/transacties/regels",
            $"/transacties/rekening/{package}",
            $"/transacties/anders/{open}",
            "/transacties/vragen",
            "/transacties?toon=te-doen",
            "/transacties/voorstellen",
            "/transacties/samen",
            "/transacties/geleend",
            "/transacties?toon=tegoed",
            $"/transacties/gebeurtenis/{store.Events()[0].Id}",
            $"/budget/regel/{store.Events()[0].LineId}",
            "/rekeningen",
            $"/rekeningen?open={bills}",
            "/rekeningen/saldi",
            "/scenarios",
            $"/scenarios/{scenario}",
            $"/scenarios/{scenario}/kosten",
            $"/scenarios/{scenario}/uitkomst",
            "/budget?without=month",
            $"/budget?regel={reserve}",
            "/instellingen/toegang",
            "/aanmelden",
            "/Error",
        ];
    }
}
