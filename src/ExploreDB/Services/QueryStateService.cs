using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ExploreDB.Services;

public class QueryOutputMessage
{
    public string Text { get; set; } = string.Empty;
    public bool IsError { get; set; } = false;
    public int? LineNumber { get; set; }

    public QueryOutputMessage() { }
    public QueryOutputMessage(string text, bool isError = false, int? lineNumber = null)
    {
        Text = text;
        IsError = isError;
        LineNumber = lineNumber;
    }

    public static implicit operator QueryOutputMessage(string text) => new(text);
    public override string ToString() => Text;
}

public class QueryTabEditorState
{
    public string? TabId { get; set; }
    public string Content { get; set; } = "";
    public int CursorLineNumber { get; set; } = 1;
    public int CursorColumn { get; set; } = 1;
    public double ScrollTop { get; set; } = 0;
    public double ScrollLeft { get; set; } = 0;
}

public class QueryTab
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "SQLQuery1.sql";
    public string Content { get; set; } = "";
    public string OriginalContent { get; set; } = "";
    public string? FilePath { get; set; }
    public bool IsPinned { get; set; } = false;
    public int CursorLineNumber { get; set; } = 1;
    public int CursorColumn { get; set; } = 1;
    public double ScrollTop { get; set; } = 0;
    public double ScrollLeft { get; set; } = 0;

    public QueryTabEditorState GetEditorStateSnapshot() => new()
    {
        Content = Content,
        CursorLineNumber = CursorLineNumber > 0 ? CursorLineNumber : 1,
        CursorColumn = CursorColumn > 0 ? CursorColumn : 1,
        ScrollTop = ScrollTop >= 0 ? ScrollTop : 0,
        ScrollLeft = ScrollLeft >= 0 ? ScrollLeft : 0
    };

    public void ApplyEditorStateSnapshot(QueryTabEditorState? state, bool applyContent = true)
    {
        if (state == null) return;
        if (applyContent && state.Content != null)
        {
            Content = state.Content;
        }
        CursorLineNumber = state.CursorLineNumber > 0 ? state.CursorLineNumber : 1;
        CursorColumn = state.CursorColumn > 0 ? state.CursorColumn : 1;
        ScrollTop = state.ScrollTop >= 0 ? state.ScrollTop : 0;
        ScrollLeft = state.ScrollLeft >= 0 ? state.ScrollLeft : 0;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDirty => Content != OriginalContent;

    public string ConnectionString { get; set; } = string.Empty;
    public string ConnectionName { get; set; } = string.Empty;

    [System.Text.Json.Serialization.JsonIgnore]
    public List<object> ResultSets { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public HashSet<int> CollapsedResultSets { get; set; } = new();

    public void ToggleResultSet(int index)
    {
        if (!CollapsedResultSets.Remove(index))
            CollapsedResultSets.Add(index);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    private readonly object _messagesLock = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public List<QueryOutputMessage> Messages { get; set; } = new();

    public void AddMessage(QueryOutputMessage message)
    {
        lock (_messagesLock)
        {
            Messages.Add(message);
        }
    }

    public void AddMessages(IEnumerable<QueryOutputMessage> messages)
    {
        lock (_messagesLock)
        {
            Messages.AddRange(messages);
        }
    }

    public void ClearMessages()
    {
        lock (_messagesLock)
        {
            Messages.Clear();
        }
    }

    public List<QueryOutputMessage> GetMessagesSnapshot()
    {
        lock (_messagesLock)
        {
            return Messages.ToList();
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasMessageErrors
    {
        get
        {
            lock (_messagesLock)
            {
                return Messages.Any(m => m.IsError || m.Text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) || m.Text.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public int MessageBadgeCount
    {
        get
        {
            lock (_messagesLock)
            {
                if (Messages.Count == 0) return 0;
                if (Messages.Any(m => m.IsError || m.Text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) || m.Text.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)))
                {
                    var errCount = Messages.Count(m => (m.IsError || m.Text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) || m.Text.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)) && !m.Text.StartsWith("Msg ", StringComparison.OrdinalIgnoreCase));
                    return errCount > 0 ? errCount : Messages.Count(m => m.IsError);
                }
                return Messages.Count(m => !string.IsNullOrWhiteSpace(m.Text) && !m.Text.StartsWith("Completion time:", StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    public void AddCompletionTime()
    {
        lock (_messagesLock)
        {
            while (Messages.Count > 0 && string.IsNullOrWhiteSpace(Messages[^1].Text))
            {
                Messages.RemoveAt(Messages.Count - 1);
            }
            if (Messages.Count > 0)
            {
                Messages.Add("");
            }
            Messages.Add($"Completion time: {DateTime.Now:yyyy-MM-ddTHH:mm:ss.fff}");
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasExecuted { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ActiveResultTab { get; set; } = "Results";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsResultsMinimized { get; set; } = false;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsResultSearchOpen { get; set; } = false;

    [System.Text.Json.Serialization.JsonIgnore]
    public string ResultSearchTerm { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ResultSearchCaseSensitive { get; set; } = false;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ResultSearchMatchWholeWord { get; set; } = false;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ResultSearchExactMatch { get; set; } = false;

    [System.Text.Json.Serialization.JsonIgnore]
    public int? ResultSearchTargetSetIndex { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int? ResultSearchTargetColumnIndex { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ResultSearchTargetColumnName { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public object? ResultSearchTargetDataRef { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasActiveColumnSearchScope
    {
        get
        {
            if (!ResultSearchTargetSetIndex.HasValue || !ResultSearchTargetColumnIndex.HasValue || string.IsNullOrEmpty(ResultSearchTargetColumnName))
                return false;
            int idx = ResultSearchTargetSetIndex.Value - 1;
            if (idx < 0 || idx >= ResultSets.Count)
                return false;
            return ReferenceEquals(ResultSets[idx], ResultSearchTargetDataRef);
        }
    }

    public void ClearColumnSearchScope()
    {
        ResultSearchTargetSetIndex = null;
        ResultSearchTargetColumnIndex = null;
        ResultSearchTargetColumnName = null;
        ResultSearchTargetDataRef = null;
    }

    public void SetColumnSearchScope(int resultSetIndex, int columnIndex, string columnName)
    {
        int idx = resultSetIndex - 1;
        if (idx < 0 || idx >= ResultSets.Count) return;
        ResultSearchTargetSetIndex = resultSetIndex;
        ResultSearchTargetColumnIndex = columnIndex;
        ResultSearchTargetColumnName = columnName;
        ResultSearchTargetDataRef = ResultSets[idx];
        IsResultSearchOpen = true;
    }

    public void ResetHiddenSearchFilterOnNewExecution()
    {
        if (IsExecuting && !IsResultSearchOpen && !string.IsNullOrEmpty(ResultSearchTerm))
        {
            ResultSearchTerm = string.Empty;
            ClearColumnSearchScope();
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsExecuting { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCancelling { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public Action? CancelAction { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public long LastExecutionTimeMs { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public long LastConnectionTimeMs { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public long LastQueryTimeMs { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int ExecElapsedSeconds { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime ExecutionStartedUtc { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCurrentQuerySelect { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CancellationTokenSource? QueryCts { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPoppedOut { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    private long _executionGeneration;

    [System.Text.Json.Serialization.JsonIgnore]
    public long ActiveExecutionId => Volatile.Read(ref _executionGeneration);

    public long BeginNewExecution() => Interlocked.Increment(ref _executionGeneration);

    public void RequestCancel()
    {
        var cancelAction = CancelAction;
        var cts = QueryCts;
        if (cancelAction == null && cts == null) return;

        _ = Task.Run(() =>
        {
            try { cancelAction?.Invoke(); } catch { }
            try
            {
                if (cts != null && !cts.IsCancellationRequested)
                {
                    cts.Cancel();
                }
            }
            catch { }
        });
    }
}

public enum QueryMode { Select, Update, Delete }

public class QueryStateService
{
    public List<QueryTab> Tabs { get; set; } = new();
    public Guid ActiveTabId { get; set; }

    public event Action<Guid>? OnTabUpdated;

    public void NotifyTabUpdated(Guid tabId)
    {
        OnTabUpdated?.Invoke(tabId);
    }

    // Tracks if the session prompt has already been shown this app lifecycle
    public bool Initialized { get; set; } = false;

    private string _tabsFilePath => Path.Combine(AppEnvironmentService.AppDataDirectory, "tabs_state.json");

    public bool HasSavedTabs()
    {
        if (!File.Exists(_tabsFilePath)) return false;
        try
        {
            var json = File.ReadAllText(_tabsFilePath);
            var loadedTabs = JsonSerializer.Deserialize<List<QueryTab>>(json);
            if (loadedTabs == null || !loadedTabs.Any())
            {
                ClearSavedState();
                return false;
            }

            // Only consider restorable if at least one tab has non-empty query content or an opened file
            bool hasMeaningfulContent = loadedTabs.Any(t => !string.IsNullOrWhiteSpace(t.Content) || !string.IsNullOrEmpty(t.FilePath));
            if (!hasMeaningfulContent)
            {
                ClearSavedState();
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public void ClearSavedState()
    {
        if (File.Exists(_tabsFilePath))
        {
            try { File.Delete(_tabsFilePath); } catch { }
        }
    }

    public async Task LoadTabsAsync()
    {
        if (File.Exists(_tabsFilePath))
        {
            try
            {
                var json = await File.ReadAllTextAsync(_tabsFilePath);
                var loadedTabs = JsonSerializer.Deserialize<List<QueryTab>>(json);
                if (loadedTabs != null && loadedTabs.Any())
                {
                    Tabs = loadedTabs;
                    ActiveTabId = Tabs.First().Id;
                    return;
                }
            }
            catch { }
        }

        Tabs.Clear();
        var initialTab = new QueryTab();
        Tabs.Add(initialTab);
        ActiveTabId = initialTab.Id;
    }

    public async Task SaveTabsAsync()
    {
        try
        {
            // If none of the tabs have meaningful content or opened files, don't store an empty session on disk
            bool hasMeaningfulContent = Tabs.Any(t => !string.IsNullOrWhiteSpace(t.Content) || !string.IsNullOrEmpty(t.FilePath));
            if (!hasMeaningfulContent)
            {
                ClearSavedState();
                return;
            }

            var json = JsonSerializer.Serialize(Tabs);
            await File.WriteAllTextAsync(_tabsFilePath, json);
        }
        catch { }
    }

    public string? CustomQuery { get; set; }

    // QueryBuilder.razor State
    public List<string> SelectedColumns { get; set; } = new();
    public HashSet<string> IgnoredRoutingTables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> AllowedNonRoutingTables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> IgnoredRoutingEdges { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string TargetTable { get; set; } = "";
    public QueryMode CurrentMode { get; set; } = QueryMode.Select;
    public string ActiveBuilderTab { get; set; } = "Available";
    public string ActiveRightTab { get; set; } = "JoinPath";
    public bool IsPathFinalized { get; set; } = false;
    public bool IsQueryOutdated { get; set; } = false;
    public string GeneratedSql { get; set; } = "-- Select columns on the left to generate a query.";
    public Dictionary<string, string?> UpdateMappings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Normalizes a table or view identifier to its canonical bracketed [schema].[name] key
    /// so PathfinderService lookups and Query Builder Blocked Hubs stay deduplicated.
    /// </summary>
    public static string NormalizeHubObjectName(string? tableName, SchemaService? schemaService = null)
    {
        if (string.IsNullOrWhiteSpace(tableName)) return string.Empty;
        var resolved = schemaService?.FindRelationObject(tableName)?.FullName;
        if (!string.IsNullOrEmpty(resolved)) return resolved;

        var (schema, name) = SchemaService.SplitSchemaAndName(tableName, schemaService);
        return !string.IsNullOrEmpty(schema) ? $"[{schema}].[{name}]" : $"[{name}]";
    }

    public HashSet<string> BuildEffectiveIgnoredRoutingTables(
        IReadOnlySet<string>? nonRoutingLookupTables,
        SchemaService? schemaService = null)
    {
        var allowedNorms = AllowedNonRoutingTables
            .Select(t => NormalizeHubObjectName(t, schemaService))
            .Where(t => !string.IsNullOrEmpty(t))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in IgnoredRoutingTables)
        {
            var norm = NormalizeHubObjectName(t, schemaService);
            if (!string.IsNullOrEmpty(norm)) set.Add(norm);
        }

        if (nonRoutingLookupTables != null)
        {
            foreach (var t in nonRoutingLookupTables)
            {
                var norm = NormalizeHubObjectName(t, schemaService);
                if (!string.IsNullOrEmpty(norm) && !allowedNorms.Contains(norm))
                {
                    set.Add(norm);
                }
            }
        }

        return set;
    }

    private static bool ContainsNormalizedHub(
        IEnumerable<string>? collection,
        string canonicalNorm,
        SchemaService? schemaService)
        => collection != null && collection.Any(t =>
            string.Equals(NormalizeHubObjectName(t, schemaService), canonicalNorm, StringComparison.OrdinalIgnoreCase));

    private static void RemoveNormalizedHub(
        HashSet<string> set,
        string canonicalNorm,
        SchemaService? schemaService)
        => set.RemoveWhere(t =>
            string.Equals(NormalizeHubObjectName(t, schemaService), canonicalNorm, StringComparison.OrdinalIgnoreCase));

    public void ToggleIgnoredRoutingTable(
        string? tableName,
        IReadOnlySet<string>? nonRoutingLookupTables,
        SchemaService? schemaService = null)
    {
        var norm = NormalizeHubObjectName(tableName, schemaService);
        if (string.IsNullOrEmpty(norm)) return;

        bool isLookupTable = ContainsNormalizedHub(nonRoutingLookupTables, norm, schemaService);
        bool isManualBlocked = ContainsNormalizedHub(IgnoredRoutingTables, norm, schemaService);
        bool isLookupAllowed = ContainsNormalizedHub(AllowedNonRoutingTables, norm, schemaService);
        bool isCurrentlyBlocked = isManualBlocked || (isLookupTable && !isLookupAllowed);

        if (isCurrentlyBlocked)
        {
            RemoveNormalizedHub(IgnoredRoutingTables, norm, schemaService);
            if (isLookupTable)
            {
                AllowedNonRoutingTables.Add(norm);
            }
        }
        else
        {
            RemoveNormalizedHub(AllowedNonRoutingTables, norm, schemaService);
            if (!isLookupTable)
            {
                IgnoredRoutingTables.Add(norm);
            }
        }
    }

    public void ClearSessionBlockedHubs(
        IReadOnlySet<string>? nonRoutingLookupTables,
        SchemaService? schemaService = null)
    {
        IgnoredRoutingTables.Clear();
        if (nonRoutingLookupTables == null) return;

        foreach (var t in nonRoutingLookupTables)
        {
            var norm = NormalizeHubObjectName(t, schemaService);
            if (!string.IsNullOrEmpty(norm))
            {
                AllowedNonRoutingTables.Add(norm);
            }
        }
    }

    public void ResetBlockedHubsForQueryReset()
    {
        IgnoredRoutingTables.Clear();
        AllowedNonRoutingTables.Clear();
    }

    public void SyncAllowedNonRoutingTables(
        IReadOnlySet<string>? nonRoutingLookupTables,
        SchemaService? schemaService = null)
    {
        if (nonRoutingLookupTables == null || nonRoutingLookupTables.Count == 0)
        {
            AllowedNonRoutingTables.Clear();
            return;
        }

        var activeNorms = nonRoutingLookupTables
            .Select(t => NormalizeHubObjectName(t, schemaService))
            .Where(t => !string.IsNullOrEmpty(t))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        AllowedNonRoutingTables.RemoveWhere(t => !activeNorms.Contains(NormalizeHubObjectName(t, schemaService)));
    }
}
