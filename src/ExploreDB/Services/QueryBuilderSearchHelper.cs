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
    public string? MatchedColumnHint { get; set; }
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

        List<QueryBuilderObjectEntry>? exactMatches = null;
        List<QueryBuilderObjectEntry>? startsWithMatches = null;
        List<QueryBuilderObjectEntry>? tokenStartsWithMatches = null;
        List<QueryBuilderObjectEntry>? containsMatches = null;
        List<QueryBuilderObjectEntry>? schemaMatches = null;
        List<QueryBuilderObjectEntry>? columnOnlyMatches = null;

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
                    entry.MatchedColumnHint = null;
                    _filtered.Add(entry);
                }
                continue;
            }

            int rank = objectTypeEnabled
                ? SchemaObjectSearchHelper.GetMatchRank(obj.Name, obj.Schema, trimmedTerm, caseSensitive, matchWholeWord, exactMatch)
                : SchemaObjectSearchHelper.RankNoMatch;

            if (rank != SchemaObjectSearchHelper.RankNoMatch)
            {
                entry.ObjectMatched = true;
                entry.MatchedColumnHint = null;

                switch (rank)
                {
                    case SchemaObjectSearchHelper.RankExact:
                        (exactMatches ??= new()).Add(entry);
                        break;
                    case SchemaObjectSearchHelper.RankStartsWith:
                        (startsWithMatches ??= new()).Add(entry);
                        break;
                    case SchemaObjectSearchHelper.RankTokenStartsWith:
                        (tokenStartsWithMatches ??= new()).Add(entry);
                        break;
                    case SchemaObjectSearchHelper.RankContains:
                        (containsMatches ??= new()).Add(entry);
                        break;
                    default:
                        (schemaMatches ??= new()).Add(entry);
                        break;
                }
                continue;
            }

            if (searchInColumns)
            {
                string? colHint = FindMatchedColumnHint(obj.Columns, trimmedTerm, caseSensitive, matchWholeWord, exactMatch);
                if (colHint != null)
                {
                    entry.ObjectMatched = false;
                    entry.MatchedColumnHint = colHint;
                    (columnOnlyMatches ??= new()).Add(entry);
                }
            }
        }

        if (hasSearch)
        {
            if (exactMatches != null) _filtered.AddRange(exactMatches);
            if (startsWithMatches != null) AppendStableByNameLength(startsWithMatches, _filtered);
            if (tokenStartsWithMatches != null) AppendStableByNameLength(tokenStartsWithMatches, _filtered);
            if (containsMatches != null) _filtered.AddRange(containsMatches);
            if (schemaMatches != null) _filtered.AddRange(schemaMatches);
            if (columnOnlyMatches != null) _filtered.AddRange(columnOnlyMatches);
        }

        _filteredSnapshot = _filtered.Count == 0 ? Array.Empty<QueryBuilderObjectEntry>() : _filtered.ToArray();
        resultsUpdated = true;
        return _filteredSnapshot;
    }

    private static void AppendStableByNameLength(List<QueryBuilderObjectEntry> source, List<QueryBuilderObjectEntry> destination)
    {
        if (source.Count > 1)
        {
            for (int i = 1; i < source.Count; i++)
            {
                var key = source[i];
                int keyLen = key.Object.Name.Length;
                int j = i - 1;
                while (j >= 0 && source[j].Object.Name.Length > keyLen)
                {
                    source[j + 1] = source[j];
                    j--;
                }
                source[j + 1] = key;
            }
        }

        destination.AddRange(source);
    }

    private static string? FindMatchedColumnHint(
        List<ColumnInfo> columns,
        string trimmedTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        string? firstMatch = null;
        int matchCount = 0;

        for (int i = 0; i < columns.Count; i++)
        {
            string colName = columns[i].Name;
            if (SchemaObjectSearchHelper.MatchesColumnName(colName, trimmedTerm, caseSensitive, matchWholeWord, exactMatch))
            {
                firstMatch ??= colName;
                matchCount++;
            }
        }

        if (matchCount == 0)
            return null;

        return matchCount == 1 ? firstMatch : $"{firstMatch} (+{matchCount - 1})";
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
