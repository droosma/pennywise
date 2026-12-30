using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class DefaultDataFolderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Without_a_setting_the_data_folder_is_pennywise_in_the_local_application_data(string? configured)
    {
        var local = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        Assert.Equal(Path.Combine(local, "pennywise"), DataFolder.Resolve(configured, development: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_configured_data_folder_is_used_as_is(bool development)
    {
        Assert.Equal("some/folder", DataFolder.Resolve("some/folder", development));
    }
}
