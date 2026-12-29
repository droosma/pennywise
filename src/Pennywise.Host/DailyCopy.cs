using Pennywise.Data;

namespace Pennywise.Host;

public sealed class DailyCopy(Copies copies, TimeProvider time, ILogger<DailyCopy> logger) : BackgroundService
{
    private static readonly TimeSpan Check = TimeSpan.FromHours(1);

    private readonly PeriodicTimer _timer = new(Check, time);

    public DateOnly? FailedOn { get; private set; }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        CopyToday();
        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _timer.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await _timer.WaitForNextTickAsync(stoppingToken))
            CopyToday();
    }

    private void CopyToday()
    {
        var now = time.GetLocalNow();
        try
        {
            if (!copies.Has(Copies.Daily, now))
                copies.Make(Copies.Daily, now);

            copies.Prune();
            FailedOn = null;
        }
        catch (Exception exception)
        {
            FailedOn = DateOnly.FromDateTime(now.DateTime);
            logger.LogError(exception, "The daily copy of the database in {Folder} failed", copies.Folder);
        }
    }
}
