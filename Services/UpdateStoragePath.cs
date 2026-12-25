using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace UsenetDownloader.Services;

internal static class UpdateStoragePath
{
    private const int ErrorInsufficientBuffer = 122;
    private const int AppModelErrorNoPackage = 15700;

    internal static string GetUpdatesRoot()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var packageFamilyName = OperatingSystem.IsWindows()
            ? GetPackageFamilyName()
            : null;

        return GetUpdatesRoot(localAppData, packageFamilyName);
    }

    internal static string GetUpdatesRoot(string localAppData, string? packageFamilyName)
    {
        var dataRoot = Path.GetFullPath(localAppData);
        if (string.IsNullOrWhiteSpace(packageFamilyName))
        {
            return Path.Combine(dataRoot, "UsenetDownloader", "Updates");
        }

        var packageCacheSuffix = Path.Combine(
            "Packages",
            packageFamilyName,
            "LocalCache",
            "Local");
        var packageCacheRoot = dataRoot.EndsWith(packageCacheSuffix, StringComparison.OrdinalIgnoreCase)
            ? dataRoot
            : Path.Combine(dataRoot, packageCacheSuffix);
        return Path.Combine(packageCacheRoot, "UsenetDownloader", "Updates");
    }

    private static string? GetPackageFamilyName()
    {
        uint bufferLength = 0;
        var result = GetCurrentPackageFamilyName(ref bufferLength, null);
        if (result == AppModelErrorNoPackage)
        {
            return null;
        }

        if (result != ErrorInsufficientBuffer)
        {
            throw new Win32Exception(result, "Could not determine the current package family name.");
        }

        var buffer = new StringBuilder(checked((int)bufferLength));
        result = GetCurrentPackageFamilyName(ref bufferLength, buffer);
        if (result != 0)
        {
            throw new Win32Exception(result, "Could not determine the current package family name.");
        }

        return buffer.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFamilyName(
        ref uint packageFamilyNameLength,
        StringBuilder? packageFamilyName);
}
