using System.Runtime.CompilerServices;

namespace Pennywise.Host.Tests;

internal static class NoSettingsReload
{
    [ModuleInitializer]
    internal static void Set() => Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
