namespace UsenetDownloader.Services;

public static class DownloadSchedule
{
    public static bool IsWithinWindow(TimeOnly currentTime, TimeOnly start, TimeOnly end)
    {
        if (start == end)
        {
            return true;
        }

        return start < end
            ? currentTime >= start && currentTime < end
            : currentTime >= start || currentTime < end;
    }

    public static DateTime GetNextWindowStart(DateTime localNow, TimeOnly start, TimeOnly end)
    {
        var currentTime = TimeOnly.FromDateTime(localNow);
        if (IsWithinWindow(currentTime, start, end))
        {
            return localNow;
        }

        var startToday = localNow.Date.Add(start.ToTimeSpan());
        return currentTime < start
            ? startToday
            : startToday.AddDays(1);
    }

    public static async Task WaitUntilAllowedAsync(
        TimeOnly start,
        TimeOnly end,
        Action<DateTime>? waiting = null,
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localNow = DateTime.Now;
            if (IsWithinWindow(TimeOnly.FromDateTime(localNow), start, end))
            {
                return;
            }

            var nextStart = GetNextWindowStart(localNow, start, end);
            waiting?.Invoke(nextStart);
            await Task.Delay(nextStart - localNow, cancellationToken);
        }
    }
}
