using System;
using System.IO;
using System.Text.Json;

namespace ExploreDB.Services;

public class UserSettings
{
    public bool AutoGenerateAliases { get; set; } = false;
    public bool UseAsKeyword { get; set; } = false;
    public bool KeepInClauseOnSingleLine { get; set; } = true;
    public string FormattingStyle { get; set; } = "Default";
    public string DisplayName { get; set; } = "";
    public string LicenseKey { get; set; } = "";
    public string AppFontSize { get; set; } = "Default";
    public int EditorFontSize { get; set; } = 14;
    public bool CopyWithSyntaxHighlighting { get; set; } = true;
    public string SlowQueryDefaultTimeWindow { get; set; } = "Last24Hours";
    public string SlowQueryDefaultMetric { get; set; } = "TotalCpu";
    public int SlowQueryTopCount { get; set; } = 10;
}

public class UserSettingsService
{
    private const string SettingsFileName = "user_settings.json";
    private readonly string _filePath;

    public UserSettings Settings { get; private set; } = new();
    public bool IsSettingsModalOpen { get; set; }

    public event Action? OnSettingsChanged;
    public event Action? OnSettingsModalStateChanged;

    public UserSettingsService()
    {
        _filePath = Path.Combine(AppEnvironmentService.AppDataDirectory, SettingsFileName);
        LoadSettings();
    }

    public void OpenSettingsModal()
    {
        IsSettingsModalOpen = true;
        OnSettingsModalStateChanged?.Invoke();
    }

    public void CloseSettingsModal()
    {
        IsSettingsModalOpen = false;
        OnSettingsModalStateChanged?.Invoke();
    }

    public void UpdateSettings(bool autoGenerateAliases, bool useAsKeyword, bool? keepInClauseOnSingleLine = null)
    {
        Settings.AutoGenerateAliases = autoGenerateAliases;
        Settings.UseAsKeyword = useAsKeyword;
        if (keepInClauseOnSingleLine.HasValue) Settings.KeepInClauseOnSingleLine = keepInClauseOnSingleLine.Value;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateFormattingStyle(string formattingStyle)
    {
        Settings.FormattingStyle = formattingStyle;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateKeepInClauseOnSingleLine(bool keepInClauseOnSingleLine)
    {
        Settings.KeepInClauseOnSingleLine = keepInClauseOnSingleLine;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateDisplayName(string displayName)
    {
        Settings.DisplayName = displayName;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateAppFontSize(string appFontSize)
    {
        Settings.AppFontSize = appFontSize;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateEditorFontSize(int editorFontSize)
    {
        Settings.EditorFontSize = editorFontSize;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateCopyWithSyntaxHighlighting(bool copyWithSyntaxHighlighting)
    {
        Settings.CopyWithSyntaxHighlighting = copyWithSyntaxHighlighting;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateLicenseKey(string licenseKey)
    {
        Settings.LicenseKey = licenseKey;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    public void UpdateSlowQueryPreferences(string timeWindow, string metric, int topCount)
    {
        Settings.SlowQueryDefaultTimeWindow = timeWindow;
        Settings.SlowQueryDefaultMetric = metric;
        Settings.SlowQueryTopCount = topCount;
        SaveSettings();
        OnSettingsChanged?.Invoke();
    }

    private void SaveSettings()
    {
        try
        {
            var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
            Directory.CreateDirectory(AppEnvironmentService.AppDataDirectory);
            File.WriteAllText(_filePath, json);
        }
        catch { }
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var loaded = JsonSerializer.Deserialize<UserSettings>(json);
                if (loaded != null)
                {
                    Settings = loaded;
                }
            }
        }
        catch { }
    }
}
