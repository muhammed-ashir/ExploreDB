using System;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Web.WebView2.Core;
using Serilog;

namespace ExploreDB;

public static class WebView2Helper
{
    public static void Configure(BlazorWebView blazorWebView, string windowName)
    {
        blazorWebView.BlazorWebViewInitialized += (sender, args) =>
        {
            try
            {
                var coreWebView = args.WebView?.CoreWebView2;
                if (coreWebView != null)
                {
                    coreWebView.PermissionRequested += HandlePermissionRequested;
                    coreWebView.FrameCreated += (s, e) =>
                    {
                        try
                        {
                            if (e.Frame != null)
                            {
                                e.Frame.PermissionRequested += HandlePermissionRequested;
                            }
                        }
                        catch (Exception frameEx)
                        {
                            Log.Warning(frameEx, "Failed to attach Frame.PermissionRequested handler for {WindowName}", windowName);
                        }
                    };

                    _ = PreGrantClipboardReadAsync(coreWebView, windowName);

                    coreWebView.ProcessFailed += (s, e) =>
                    {
                        Log.Error(
                            "WebView2 ProcessFailed in {WindowName}: Kind={ProcessFailedKind}, Reason={Reason}, ExitCode={ExitCode}, Description={ProcessDescription}",
                            windowName, e.ProcessFailedKind, e.Reason, e.ExitCode, e.ProcessDescription);

                        // If a non-fatal process (e.g. GPU process) exited, Chromium auto-recovers.
                        // If the main render process crashed or became unresponsive, attempt automatic reload.
                        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                        {
                            try
                            {
                                Application.Current.Dispatcher.Invoke(() =>
                                {
                                    Log.Information("Attempting to reload WebView2 after RenderProcessExited in {WindowName}...", windowName);
                                    args.WebView?.Reload();
                                });
                            }
                            catch (Exception reloadEx)
                            {
                                Log.Error(reloadEx, "Failed to reload WebView2 after RenderProcessExited in {WindowName}", windowName);
                            }
                        }
                    };
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to attach ProcessFailed handler for {WindowName}", windowName);
            }
        };
    }

    private static void HandlePermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead)
        {
            e.State = CoreWebView2PermissionState.Allow;
            e.SavesInProfile = true;
            e.Handled = true;
        }
    }

    private static async Task PreGrantClipboardReadAsync(CoreWebView2 coreWebView, string windowName)
    {
        try
        {
            var profile = coreWebView.Profile;
            if (profile == null) return;

            var origins = new[] { "https://0.0.0.0", "http://0.0.0.0" };
            foreach (var origin in origins)
            {
                try
                {
                    await profile.SetPermissionStateAsync(
                        CoreWebView2PermissionKind.ClipboardRead,
                        origin,
                        CoreWebView2PermissionState.Allow);
                }
                catch { }
            }

            if (Uri.TryCreate(coreWebView.Source, UriKind.Absolute, out var sourceUri) &&
                (sourceUri.Scheme == Uri.UriSchemeHttps || sourceUri.Scheme == Uri.UriSchemeHttp))
            {
                var sourceOrigin = sourceUri.GetLeftPart(UriPartial.Authority);
                if (!string.Equals(sourceOrigin, "https://0.0.0.0", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(sourceOrigin, "http://0.0.0.0", StringComparison.OrdinalIgnoreCase))
                {
                    await profile.SetPermissionStateAsync(
                        CoreWebView2PermissionKind.ClipboardRead,
                        sourceOrigin,
                        CoreWebView2PermissionState.Allow);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to pre-grant ClipboardRead permission for {WindowName}", windowName);
        }
    }

    public static async Task SafeDisposeAsync(BlazorWebView? blazorWebView, string windowName)
    {
        if (blazorWebView == null) return;

        try
        {
            await blazorWebView.DisposeAsync();
            Log.Debug("Successfully disposed BlazorWebView for {WindowName}", windowName);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception while disposing BlazorWebView for {WindowName}", windowName);
        }
    }
}
