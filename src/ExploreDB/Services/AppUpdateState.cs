namespace ExploreDB.Services;

/// <summary>
/// Coordinates startup update checks and hourly non-blocking update notification state.
/// </summary>
public sealed class AppUpdateState
{
    public UpdateInfo? CurrentUpdate { get; private set; }
    public bool IsStoreUpdate { get; private set; }
    public bool IsBannerDismissed { get; private set; }
    public bool IsDownloading { get; private set; }
    public bool DownloadFailed { get; private set; }
    public bool InstallerLaunched { get; private set; }
    public bool StoreUpdateReadyToRestart { get; private set; }
    public double DownloadProgress { get; private set; }

    public bool IsMandatoryModalVisible => CurrentUpdate?.IsMandatory == true;

    public bool IsNonBlockingBannerVisible =>
        CurrentUpdate is { IsMandatory: false } && !IsBannerDismissed;

    public bool ShouldPollOnTimer =>
        !IsDownloading
        && !StoreUpdateReadyToRestart
        && !InstallerLaunched
        && CurrentUpdate?.IsMandatory != true;

    public void ApplyStartupStoreUpdate()
    {
        IsStoreUpdate = true;
        CurrentUpdate = new UpdateInfo("STORE_UPDATE", true);
        IsBannerDismissed = false;
        DownloadFailed = false;
    }

    public void ApplyStartupExternalUpdate(UpdateInfo? update)
    {
        IsStoreUpdate = false;
        CurrentUpdate = update;
        IsBannerDismissed = false;
        DownloadFailed = false;
    }

    public bool ApplyPolledStoreUpdate()
    {
        if (!ShouldPollOnTimer)
        {
            return false;
        }

        IsStoreUpdate = true;
        CurrentUpdate = new UpdateInfo("STORE_UPDATE", false);
        IsBannerDismissed = false;
        DownloadFailed = false;
        return true;
    }

    public bool ApplyPolledExternalUpdate(UpdateInfo? update)
    {
        if (!ShouldPollOnTimer)
        {
            return false;
        }

        if (update == null)
        {
            if (CurrentUpdate is { IsMandatory: false })
            {
                CurrentUpdate = null;
                IsStoreUpdate = false;
                IsBannerDismissed = false;
                DownloadFailed = false;
                return true;
            }

            return false;
        }

        IsStoreUpdate = false;
        CurrentUpdate = update with { IsMandatory = false };
        IsBannerDismissed = false;
        DownloadFailed = false;
        return true;
    }

    public bool DismissBanner()
    {
        if (CurrentUpdate is not { IsMandatory: false })
        {
            return false;
        }

        IsBannerDismissed = true;
        return true;
    }

    public bool TryBeginDownload()
    {
        if (CurrentUpdate == null || IsDownloading || StoreUpdateReadyToRestart || InstallerLaunched)
        {
            return false;
        }

        IsDownloading = true;
        DownloadFailed = false;
        DownloadProgress = 0;
        return true;
    }

    public void ReportProgress(double percent)
    {
        DownloadProgress = Math.Min(100.0, Math.Max(0.0, percent));
    }

    public void CompleteDownload(bool success, bool isStoreUpdate)
    {
        IsDownloading = false;

        if (success)
        {
            if (isStoreUpdate)
            {
                StoreUpdateReadyToRestart = true;
            }
            else
            {
                InstallerLaunched = true;
            }
        }
        else
        {
            DownloadFailed = true;
        }
    }
}
