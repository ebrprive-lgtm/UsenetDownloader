using System.Runtime.InteropServices;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace UsenetDownloader.Services;

public sealed class WindowsNotificationService
{
    public string? ShowDownloadResult(string downloadName, string status, string downloadFolder)
    {
        try
        {
            var title = status switch
            {
                "Completed" => "Download complete",
                "Completed with warnings" => "Download finished with warnings",
                "Failed" => "Download failed",
                _ => "Download finished"
            };
            var builder = new AppNotificationBuilder()
                .AddText(title)
                .AddText(downloadName);
            if (Directory.Exists(downloadFolder))
            {
                builder.AddButton(new AppNotificationButton("Open download folder")
                    .SetInvokeUri(new Uri(Path.GetFullPath(downloadFolder))));
            }

            AppNotificationManager.Default.Show(builder.BuildNotification());
            return null;
        }
        catch (Exception exception) when (exception is COMException
            or ArgumentException
            or FormatException
            or InvalidOperationException)
        {
            return $"Could not show the Windows download notification: {exception.Message}";
        }
    }
}
