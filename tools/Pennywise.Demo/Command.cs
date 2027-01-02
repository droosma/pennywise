using Pennywise.Data;
using Pennywise.Demo;

return await Command.Run(args, Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"), Console.Out, Console.Error);

namespace Pennywise.Demo
{
    public static class Command
    {
        private const string Usage = """
            Use:
              fill <folder>                      fill an empty development folder with the demo household
              shoot <folder> <address> <out>     take a picture of every page of the app at <address>
              tidy                               remove the temporary folders of runs that are over
            """;

        private static readonly int[] Widths = [1920, 1280, 390];

        public static async Task<int> Run(string[] args, string? environment, TextWriter output, TextWriter error,
            TimeSpan? patience = null, Browser? browser = null)
        {
            try
            {
                switch (args)
                {
                    case ["fill", var folder]:
                        Household.Fill(folder, DateOnly.FromDateTime(DateTime.Now), environment);
                        output.WriteLine($"The demo household is in {folder}");
                        return 0;
                    case ["shoot", var folder, var address, var pictures]:
                        await using (var own = browser is null ? await Browser.Start() : null)
                            return await Shoot(
                                browser ?? own!, Pages.Of(folder), address.TrimEnd('/'), pictures, patience, output);
                    case ["tidy"]:
                        TemporaryFolders.RemoveLeftOversOnce();
                        return 0;
                    default:
                        error.WriteLine(Usage);
                        return 2;
                }
            }
            catch (InvalidOperationException exception)
            {
                error.WriteLine(exception.Message);
                return 1;
            }
        }

        private static async Task<int> Shoot(Browser browser, IReadOnlyList<string> pages, string address, string pictures,
            TimeSpan? patience, TextWriter output)
        {
            Directory.CreateDirectory(pictures);
            var looks = Widths.SelectMany(width => new[] { (Width: width, Dark: true), (Width: width, Dark: false) });
            var shot = await Task.WhenAll(looks.Select(look => Shoot(browser, pages, address, pictures, patience, look.Width, look.Dark)));
            var measured = shot.SelectMany(found => found).ToList();

            output.WriteLine($"{"page",-40}{"width",6}{"height",8}  scrolls sideways");
            foreach (var page in pages)
                foreach (var found in measured.Where(found => found.Page == page && found.Dark))
                    output.WriteLine(
                        $"{page,-40}{found.Measured.Width,6}{found.Measured.Height,8}  {(found.Measured.ScrollsSideways ? "yes" : "no")}");

            var failed = measured.Where(found => found.Measured.Status != 200 || found.Measured.Path != found.Page)
                .Select(found => $"{found.Page} did not open: status {found.Measured.Status}, at {found.Measured.Path}")
                .Distinct()
                .ToList();
            failed.ForEach(output.WriteLine);
            return failed.Count == 0 ? 0 : 1;
        }

        private static async Task<List<(string Page, bool Dark, Measured Measured)>> Shoot(
            Browser browser, IReadOnlyList<string> pages, string address, string pictures, TimeSpan? patience, int width, bool dark)
        {
            await using var tab = await browser.NewTab();
            var found = new List<(string, bool, Measured)>();
            var page = "/aanmelden";
            try
            {
                await tab.SignIn(address);
                await tab.Look(width, dark);
                tab.Patience = patience ?? tab.Patience;
                foreach (var next in pages)
                {
                    page = next;
                    await tab.Open(address + page);
                    var measured = await tab.Read(width);
                    await File.WriteAllBytesAsync(
                        Path.Combine(pictures, $"{FileName(page)}-{width}-{(dark ? "dark" : "light")}.png"),
                        await tab.Picture(measured));
                    found.Add((page, dark, measured));
                }
            }
            catch (TimeoutException)
            {
                throw new InvalidOperationException(
                    $"{page} did not load at {width} pixels within {tab.Patience.TotalSeconds} seconds.");
            }

            return found;
        }

        private static string FileName(string page) => page == "/"
            ? "overview"
            : string.Join('-', page.Split(['/', '?', '='], StringSplitOptions.RemoveEmptyEntries));
    }
}
