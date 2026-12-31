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
            """;

        private static readonly int[] Widths = [1280, 390];

        public static async Task<int> Run(string[] args, string? environment, TextWriter output, TextWriter error,
            TimeSpan? patience = null)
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
                        return await Shoot(Pages.Of(folder), address.TrimEnd('/'), pictures, patience, output);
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

        private static async Task<int> Shoot(IReadOnlyList<string> pages, string address, string pictures,
            TimeSpan? patience, TextWriter output)
        {
            Directory.CreateDirectory(pictures);
            var looks = Widths.SelectMany(width => new[] { (Width: width, Dark: true), (Width: width, Dark: false) });
            var shot = await Task.WhenAll(looks.Select(look => Shoot(pages, address, pictures, patience, look.Width, look.Dark)));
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
            IReadOnlyList<string> pages, string address, string pictures, TimeSpan? patience, int width, bool dark)
        {
            await using var browser = await Browser.Start();
            browser.Patience = patience ?? browser.Patience;
            var found = new List<(string, bool, Measured)>();
            var page = "/aanmelden";
            try
            {
                await browser.SignIn(address);
                await browser.Look(width, dark);
                foreach (var next in pages)
                {
                    page = next;
                    await browser.Open(address + page);
                    var measured = await browser.Read(width);
                    await File.WriteAllBytesAsync(
                        Path.Combine(pictures, $"{FileName(page)}-{width}-{(dark ? "dark" : "light")}.png"),
                        await browser.Picture(measured));
                    found.Add((page, dark, measured));
                }
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"{page} did not load at {width} pixels within {browser.Patience.TotalSeconds} seconds.");
            }

            return found;
        }

        private static string FileName(string page) => page == "/"
            ? "overview"
            : string.Join('-', page.Split(['/', '?', '='], StringSplitOptions.RemoveEmptyEntries));
    }
}
