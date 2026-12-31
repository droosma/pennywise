namespace Pennywise.Core.Tests;

[CollectionDefinition(nameof(SettlementsSpeedTests), DisableParallelization = true)]
public sealed class SettlementsSpeedCollection;

[Collection(nameof(SettlementsSpeedTests))]
public sealed class SettlementsSpeedTests
{
    private const string Joint = "NL00TEST0123456789";

    // The processor time of this process, not the clock: other programs on a busy machine do not count.
    // No other test of this project runs at the same time.
    [Fact]
    public void Two_thousand_payments_take_less_than_a_second_of_processor_time()
    {
        var random = new Random(1);
        var rows = Enumerable.Range(1, 2000)
            .Select(id => new StoredTransaction(id, 1, new BankTransaction(
                Joint, $"T{id}", new DateOnly(2026, 3, 1).AddDays(random.Next(0, 365)),
                (id % 2 == 0 ? 1 : -1) * random.Next(1000, 100000) / 100m,
                "", $"Voorbeeld {id}", "Overboeking", "", null, null)))
            .ToArray();
        Account[] own = [new(1, Joint, "Joint", AccountKind.Joint, "joint")];

        var fastest = Enumerable.Range(0, 3).Min(_ =>
        {
            var before = Environment.CpuUsage.TotalTime;
            Assert.NotEmpty(Settlements.Suggest(rows, own, billsAccount: 2));
            return Environment.CpuUsage.TotalTime - before;
        });

        Assert.True(fastest < TimeSpan.FromSeconds(1), $"took {fastest}");
    }
}
