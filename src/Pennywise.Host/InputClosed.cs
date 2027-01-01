namespace Pennywise.Host;

internal static class InputClosed
{
    public static void StopWhenInputCloses(this WebApplication app) => new Thread(() =>
    {
        using var input = Console.OpenStandardInput();
        input.CopyTo(Stream.Null);
        app.Lifetime.StopApplication();
    }) { IsBackground = true }.Start();
}
