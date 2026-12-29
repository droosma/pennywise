using Pennywise.Data;

namespace Pennywise.Host;

internal static class DataFolderWarning
{
    public static void WarnWhenOpenToOthers(this ILogger logger, string folder)
    {
        if (DataFolder.IsOpenToOthers(folder))
        {
            logger.LogWarning(
                "The data folder {Folder} is open to other users of this machine and Pennywise cannot close it. " +
                "Run chmod 700 on it as its owner, or choose a folder of the account that runs Pennywise.",
                folder);
        }
    }
}
