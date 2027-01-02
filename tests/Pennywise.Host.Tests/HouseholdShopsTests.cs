using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed class HouseholdShopsTests
{
    [Fact]
    public void No_two_different_shops_of_the_household_become_one()
    {
        using var host = new TemporaryHost();
        Household.Fill(host.Folder, MeasuredHousehold.Today, "Development");
        var payments = new TransactionStore(new Database(host.Folder)).Payments();

        var shops = ShopName.Group(payments.Select(payment => (payment.Id, payment.Transaction)));
        var names = payments
            .Where(payment => shops.ContainsKey(payment.Id))
            .GroupBy(payment => shops[payment.Id], payment => payment.Transaction.CounterName)
            .ToDictionary(shop => shop.Key, shop => shop.Distinct().Count());

        Assert.Equal(
            [
                "greenmarket:9", "voorbeeld beach cafe:1", "voorbeeld border fuel:1", "voorbeeld cable car:1",
                "voorbeeld coffee:4", "voorbeeld flowers:1", "voorbeeld fuel station:1", "voorbeeld market baker:1",
                "voorbeeld market cheese:1", "voorbeeld market fish:1", "voorbeeld market fruit:1",
                "voorbeeld mountain hotel:1", "voorbeeld park kiosk:1", "voorbeeld sea market:1", "voorbeeld theme park:1",
                "voorbeeld valley bakery:1",
            ],
            names.OrderBy(shop => shop.Key, StringComparer.Ordinal).Select(shop => $"{shop.Key}:{shop.Value}"));
    }
}
