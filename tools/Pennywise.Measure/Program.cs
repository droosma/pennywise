using Pennywise.Measure;
using Pennywise.Model;

var address = Environment.GetEnvironmentVariable("Model__Url");
var name = Environment.GetEnvironmentVariable("Model__Name");
if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || string.IsNullOrWhiteSpace(name))
{
    Console.Error.WriteLine("Set Model__Url and Model__Name. Model__Key and Model__Think are optional.");
    return 2;
}

var samples = Samples.Read(File.ReadAllText(args.Length > 0 ? args[0] : Path.Combine("samples", "groups.json")));
using var client = new ModelClient(new ModelOptions
{
    Url = url,
    Name = name,
    Key = Environment.GetEnvironmentVariable("Model__Key"),
    Think = !bool.TryParse(Environment.GetEnvironmentVariable("Model__Think"), out var think) || think,
});

var finished = await Measurement.Run(
    samples, (system, user, schema) => client.Ask(system, user, schema, CancellationToken.None), Console.Out);
return finished ? 0 : 1;
