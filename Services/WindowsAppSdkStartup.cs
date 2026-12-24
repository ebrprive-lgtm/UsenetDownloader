using System.Runtime.CompilerServices;

namespace UsenetDownloader.Services;

internal static class WindowsAppSdkStartup
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        Environment.SetEnvironmentVariable(
            "MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY",
            AppContext.BaseDirectory);
    }
}
