using System.Diagnostics;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed class BrowserStartTests
{
    [Fact]
    public async Task A_Chromium_that_ends_before_it_listens_gives_its_exit_code_and_output()
    {
        var folder = new DirectoryInfo(TemporaryFolders.Create("broken"));
        try
        {
            var broken = Path.Combine(folder.FullName, "chromium");
            File.WriteAllText(broken, "#!/bin/sh\necho 'error while loading shared libraries: libnss3.so' >&2\nexit 3\n");
            using (var chmod = Process.Start("chmod", ["+x", broken]))
                await chmod.WaitForExitAsync();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Browser.Start(broken));

            Assert.Equal(
                "Chromium did not start, it ended with exit code 3:\nerror while loading shared libraries: libnss3.so",
                error.Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
