using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

#if WINDOWS
using Windows.Services.Store;
#endif

namespace ExploreDB.Services;

public class StoreUpdateService
{
    private readonly ILogger<StoreUpdateService> _logger;

    public StoreUpdateService(ILogger<StoreUpdateService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Checks if there are any mandatory or optional updates in the Microsoft Store.
    /// </summary>
    public async Task<bool> CheckForUpdateAsync()
    {
#if WINDOWS
        try
        {
            _logger.LogInformation("Checking for Microsoft Store updates...");
            var storeContext = await GetInitializedStoreContextAsync();

            var updates = await storeContext.GetAppAndOptionalStorePackageUpdatesAsync();
            int count = updates?.Count ?? 0;
            if (count > 0)
            {
                _logger.LogInformation("Found {Count} available Store updates.", count);
                return true;
            }
            else
            {
                _logger.LogInformation("Microsoft Store check completed: App is up-to-date (0 updates found).");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check for Microsoft Store updates.");
        }
#else
        _logger.LogInformation("Store updates are only supported on Windows.");
#endif
        return false;
    }

    /// <summary>
    /// Prompts the user to download and install the updates.
    /// This will automatically close and restart the app if the update is successful.
    /// </summary>
    public async Task<bool> DownloadAndInstallUpdateAsync(Action<double>? progressCallback = null)
    {
#if WINDOWS
        try
        {
            _logger.LogInformation("Initiating download and installation of Microsoft Store updates...");
            var storeContext = await GetInitializedStoreContextAsync();

            var updates = await storeContext.GetAppAndOptionalStorePackageUpdatesAsync();
            if (updates != null && updates.Count > 0)
            {
                _logger.LogInformation("Requesting download and install for {Count} Store packages...", updates.Count);
                var operation = storeContext.RequestDownloadAndInstallStorePackageUpdatesAsync(updates);
                
                operation.Progress = (asyncInfo, progressInfo) =>
                {
                    if (progressCallback != null && progressInfo.PackageDownloadSizeInBytes > 0)
                    {
                        double percentage = ((double)progressInfo.PackageBytesDownloaded / progressInfo.PackageDownloadSizeInBytes) * 100.0;
                        progressCallback(Math.Min(100.0, Math.Max(0.0, percentage)));
                    }
                };

                var result = await operation;
                _logger.LogInformation("Store package update operation completed with OverallState: {State}", result.OverallState);
                
                if (result.OverallState == StorePackageUpdateState.Completed)
                {
                    return true;
                }
                else
                {
                    _logger.LogWarning("Store update didn't complete successfully. State: {State}", result.OverallState);
                }
            }
            else
            {
                _logger.LogWarning("DownloadAndInstallUpdateAsync called, but no Store package updates were found.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to download and install Microsoft Store updates.");
        }
#endif
        return false;
    }

#if WINDOWS
    private async Task<StoreContext> GetInitializedStoreContextAsync()
    {
        var app = System.Windows.Application.Current;
        if (app?.Dispatcher != null && !app.Dispatcher.CheckAccess())
        {
            return await app.Dispatcher.InvokeAsync(CreateStoreContextOnUiThread).Task;
        }

        return CreateStoreContextOnUiThread();
    }

    private StoreContext CreateStoreContextOnUiThread()
    {
        var storeContext = StoreContext.GetDefault();
        var mainWindow = System.Windows.Application.Current?.MainWindow;
        if (mainWindow != null)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle;
            if (hwnd != IntPtr.Zero)
            {
                WinRT.Interop.InitializeWithWindow.Initialize(storeContext, hwnd);
            }
            else
            {
                _logger.LogWarning("StoreUpdateService: MainWindow handle is zero, StoreContext initialized without explicit HWND.");
            }
        }
        else
        {
            _logger.LogWarning("StoreUpdateService: MainWindow is null, StoreContext initialized without explicit HWND.");
        }

        return storeContext;
    }
#endif
}
