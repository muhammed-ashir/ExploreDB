using System;
using System.Collections.Generic;

namespace ExploreDB.Services;

/// <summary>
/// Caches filtered Explorer lists per render/filter state so page count, item count,
/// pagination loops, and page slicing evaluate filtering once in O(N) instead of on every property read.
/// </summary>
public sealed class ExplorerFilterCache<T>
{
    private IReadOnlyList<T>? _cachedSource;
    private int _cachedSourceCount = -1;
    private string _cachedSearchTerm = string.Empty;
    private int _cachedFlags = int.MinValue;
    private bool _cachedHasBaseFilter;
    private bool _dirty = true;
    private readonly List<T> _filtered = new();

    public void Invalidate() => _dirty = true;

    public IReadOnlyList<T> GetFiltered(
        IReadOnlyList<T> source,
        string? searchTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch,
        int extraFlags,
        Func<T, string, bool> searchPredicate,
        Func<T, bool>? baseFilter = null)
    {
        bool hasBaseFilter = baseFilter != null;
        string normalizedTerm = string.IsNullOrWhiteSpace(searchTerm) ? string.Empty : searchTerm.Trim();
        int flags = (caseSensitive ? 1 : 0)
                  | (matchWholeWord ? 2 : 0)
                  | (exactMatch ? 4 : 0)
                  | (extraFlags << 3);

        if (!_dirty &&
            ReferenceEquals(_cachedSource, source) &&
            _cachedSourceCount == source.Count &&
            _cachedFlags == flags &&
            _cachedHasBaseFilter == hasBaseFilter &&
            string.Equals(_cachedSearchTerm, normalizedTerm, StringComparison.Ordinal))
        {
            return _filtered;
        }

        _dirty = false;
        _cachedSource = source;
        _cachedSourceCount = source.Count;
        _cachedSearchTerm = normalizedTerm;
        _cachedFlags = flags;
        _cachedHasBaseFilter = hasBaseFilter;

        _filtered.Clear();
        bool hasSearch = normalizedTerm.Length > 0;
        if (!hasSearch && baseFilter == null)
        {
            if (_filtered.Capacity < source.Count)
                _filtered.Capacity = source.Count;

            for (int i = 0; i < source.Count; i++)
                _filtered.Add(source[i]);

            return _filtered;
        }

        for (int i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (baseFilter != null && !baseFilter(item))
                continue;
            if (!hasSearch || searchPredicate(item, normalizedTerm))
                _filtered.Add(item);
        }

        return _filtered;
    }

    public static IReadOnlyList<T> GetPage(IReadOnlyList<T> items, int currentPage, int pageSize)
    {
        if (items.Count == 0 || pageSize <= 0)
            return Array.Empty<T>();

        int start = Math.Max(0, (currentPage - 1) * pageSize);
        if (start >= items.Count)
            return Array.Empty<T>();

        int count = Math.Min(pageSize, items.Count - start);
        if (items is List<T> list)
            return list.GetRange(start, count);

        var slice = new T[count];
        for (int i = 0; i < count; i++)
            slice[i] = items[start + i];
        return slice;
    }

    public static int GetTotalPages(int totalCount, int pageSize)
        => pageSize <= 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
}
