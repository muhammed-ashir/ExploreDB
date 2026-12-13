using System;
using System.Collections.Generic;
using System.Linq;

namespace ExploreDB.Services;

/// <summary>
/// Precomputed UI metadata and match state for an Available Table or View row in Query Builder.
/// </summary>
public sealed class QueryBuilderObjectEntry
{
    public RelationObjectInfo Object { get; init; } = default!;
    public string TableId { get; init; } = string.Empty;
    public string CheckboxId { get; init; } = string.Empty;
    public string TooltipHtml { get; init; } = string.Empty;
    public bool ObjectMatched { get; set; }
}

/// <summary>
/// Caches precomputed Table/View entries and performs zero-column-allocation filtering
/// so typing in Query Builder stays instantaneous even on schemas with thousands of tables and columns.
/// </summary>
public sealed class QueryBuilderFilterCache
{
    private IReadOnlyList<TableInfo>? _cachedTablesRef;
    private IReadOnlyList<ViewInfo>? _cachedViewsRef;
    private int _cachedTablesCount = -1;
    private int _cachedViewsCount = -1;
    private bool _sourceDirty = true;

    private string _cachedSearchTerm = string.Empty;
    private int _cachedFlags = int.MinValue;
    private bool _filterDirty = true;

    private readonly List<QueryBuilderObjectEntry> _allEntries = new();
    private readonly List<QueryBuilderObjectEntry> _filtered = new();
    private IReadOnlyList<QueryBuilderObjectEntry> _filteredSnapshot = Array.Empty<QueryBuilderObjectEntry>();

    public void Invalidate()
    {
        _sourceDirty = true;
        _filterDirty = true;
    }

    public static string BuildTableId(RelationObjectInfo obj)
        => (obj.IsView ? "view_" : "table_") + obj.FullName.Replace(".", "_").Replace("\"", "");

    public static string BuildCheckboxId(RelationObjectInfo obj)
        => $"{(obj.IsView ? "view" : "table")}-{obj.Schema}-{obj.Name}"
            .Replace("[", "")
            .Replace("]", "")
            .Replace(".", "-")
            .Replace(" ", "-");

    public static string FormatTooltipHtml(RelationObjectInfo obj)
        => $"<b>Type:</b> {(obj.IsView ? "View" : "Table")}<br/><b>Name:</b> {obj.Name}<br/><b>Schema:</b> {obj.Schema.ToLower()}";

    public IReadOnlyList<QueryBuilderObjectEntry> GetFiltered(
        IReadOnlyList<TableInfo> tables,
        IReadOnlyList<ViewInfo> views,
        string? searchTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch,
        bool searchInTables,
        bool searchInViews,
        bool searchInColumns,
        out bool resultsUpdated)
    {
        bool schemaChanged = _sourceDirty ||
            !ReferenceEquals(_cachedTablesRef, tables) ||
            !ReferenceEquals(_cachedViewsRef, views) ||
            _cachedTablesCount != tables.Count ||
            _cachedViewsCount != views.Count;

        if (schemaChanged)
        {
            RebuildSourceEntries(tables, views);
            _filterDirty = true;
        }

        string trimmedTerm = string.IsNullOrWhiteSpace(searchTerm) ? string.Empty : searchTerm.Trim();
        int flags = (caseSensitive ? 1 : 0)
                  | (matchWholeWord ? 2 : 0)
                  | (exactMatch ? 4 : 0)
                  | (searchInTables ? 8 : 0)
                  | (searchInViews ? 16 : 0)
                  | (searchInColumns ? 32 : 0);

        if (!_filterDirty &&
            _cachedFlags == flags &&
            string.Equals(_cachedSearchTerm, trimmedTerm, StringComparison.Ordinal))
        {
            resultsUpdated = false;
            return _filteredSnapshot;
        }

        _filterDirty = false;
        _cachedFlags = flags;
        _cachedSearchTerm = trimmedTerm;

        _filtered.Clear();
        bool hasSearch = trimmedTerm.Length > 0;

        for (int i = 0; i < _allEntries.Count; i++)
        {
            var entry = _allEntries[i];
            var obj = entry.Object;
            bool objectTypeEnabled = obj.IsView ? searchInViews : searchInTables;

            if (!hasSearch)
            {
                if (objectTypeEnabled)
                {
                    entry.ObjectMatched = true;
                    _filtered.Add(entry);
                }
                continue;
            }

            bool objectMatches = objectTypeEnabled &&
                SchemaObjectSearchHelper.MatchesTrimmed(obj.Name, obj.Schema, trimmedTerm, caseSensitive, matchWholeWord, exactMatch);

            if (objectMatches)
            {
                entry.ObjectMatched = true;
                _filtered.Add(entry);
                continue;
            }

            if (searchInColumns && AnyColumnMatches(obj.Columns, trimmedTerm, caseSensitive, matchWholeWord, exactMatch))
            {
                entry.ObjectMatched = false;
                _filtered.Add(entry);
            }
        }

        _filteredSnapshot = _filtered.Count == 0 ? Array.Empty<QueryBuilderObjectEntry>() : _filtered.ToArray();
        resultsUpdated = true;
        return _filteredSnapshot;
    }

    public static IReadOnlyList<ColumnInfo> GetMatchingColumns(
        QueryBuilderObjectEntry entry,
        string? searchTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        if (entry.ObjectMatched || string.IsNullOrWhiteSpace(searchTerm))
            return entry.Object.Columns;

        string trimmedTerm = searchTerm.Trim();
        if (trimmedTerm.Length == 0)
            return entry.Object.Columns;

        var matched = new List<ColumnInfo>();
        var cols = entry.Object.Columns;
        for (int i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            if (SchemaObjectSearchHelper.MatchesColumnName(c.Name, trimmedTerm, caseSensitive, matchWholeWord, exactMatch))
            {
                matched.Add(c);
            }
        }

        return matched;
    }

    public static bool IsAllColumnsSelected(RelationObjectInfo table, IReadOnlySet<string> selectedColumnSet)
    {
        var cols = table.Columns;
        if (cols.Count == 0) return false;
        for (int i = 0; i < cols.Count; i++)
        {
            if (!selectedColumnSet.Contains($"{table.FullName}.{cols[i].Name}"))
                return false;
        }
        return true;
    }

    private void RebuildSourceEntries(IReadOnlyList<TableInfo> tables, IReadOnlyList<ViewInfo> views)
    {
        _sourceDirty = false;
        _cachedTablesRef = tables;
        _cachedViewsRef = views;
        _cachedTablesCount = tables.Count;
        _cachedViewsCount = views.Count;

        _allEntries.Clear();
        if (_allEntries.Capacity < tables.Count + views.Count)
            _allEntries.Capacity = tables.Count + views.Count;

        for (int i = 0; i < tables.Count; i++)
        {
            _allEntries.Add(CreateEntry(SchemaService.ToRelationObjectInfo(tables[i])));
        }

        for (int i = 0; i < views.Count; i++)
        {
            _allEntries.Add(CreateEntry(SchemaService.ToRelationObjectInfo(views[i])));
        }
    }

    private static QueryBuilderObjectEntry CreateEntry(RelationObjectInfo obj) => new()
    {
        Object = obj,
        TableId = BuildTableId(obj),
        CheckboxId = BuildCheckboxId(obj),
        TooltipHtml = FormatTooltipHtml(obj),
        ObjectMatched = true
    };

    private static bool AnyColumnMatches(
        IReadOnlyList<ColumnInfo> columns,
        string trimmedTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        for (int i = 0; i < columns.Count; i++)
        {
            if (SchemaObjectSearchHelper.MatchesColumnName(columns[i].Name, trimmedTerm, caseSensitive, matchWholeWord, exactMatch))
                return true;
        }
        return false;
    }
}
