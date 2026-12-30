using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Pennywise.Model;

namespace Pennywise.Host;

internal static class ModelSetup
{
    private const int DefaultLimit = 80;

    public static string? AddModel(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var address = configuration["Model:Url"];
        if (string.IsNullOrWhiteSpace(address))
            return null;

        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            return "Model:Url is not an http or https address";

        var name = configuration["Model:Name"];
        if (string.IsNullOrWhiteSpace(name))
            return "Model:Name is missing";

        var think = true;
        var thinkSetting = configuration["Model:Think"];
        if (!string.IsNullOrWhiteSpace(thinkSetting) && !bool.TryParse(thinkSetting, out think))
            return "Model:Think is not true or false";

        var limit = DefaultLimit;
        var limitSetting = configuration["Model:Limit"];
        if (!string.IsNullOrWhiteSpace(limitSetting)
            && (!int.TryParse(limitSetting, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit > 100))
        {
            return "Model:Limit is not a number from 0 to 100";
        }

        if (CheckHost(url.IdnHost) is { } problem)
            return problem;

        var options = new ModelOptions { Url = url, Name = name, Key = configuration["Model:Key"], Think = think };
        builder.Services.AddSingleton(_ => new ModelClient(options));
        builder.Services.AddSingleton(services =>
            new ProposingModel(name, limit, services.GetRequiredService<ModelClient>().Ask));
        return null;
    }

    private static string? CheckHost(string host)
    {
        try
        {
            return Dns.GetHostAddresses(host).All(PrivateAddress.IsPrivate)
                ? null
                : "Model:Url is not in a private network";
        }
        catch (SocketException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return "Model:Url is not the address of a server";
        }
    }
}
