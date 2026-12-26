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
        => GetFilteredCore(source, searchTerm, caseSensitive, matchWholeWord, exactMatch, extraFlags, searchPredicate, rankEvaluator: null, baseFilter);

    public IReadOnlyList<T> GetFiltered(
        IReadOnlyList<T> source,
        string? searchTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch,
        int extraFlags,
        Func<T, string?> nameSelector,
        Func<T, string?> schemaSelector,
        Func<T, bool>? baseFilter = null)
        => GetFilteredCore(
            source,
            searchTerm,
            caseSensitive,
            matchWholeWord,
            exactMatch,
            extraFlags,
            searchPredicate: null,
            rankEvaluator: (item, term) =>
            {
                string? name = nameSelector(item);
                int rank = SchemaObjectSearchHelper.GetMatchRank(name, schemaSelector(item), term, caseSensitive, matchWholeWord, exactMatch);
                int sortLen = rank <= SchemaObjectSearchHelper.RankTokenStartsWith ? (name?.Length ?? 0) : int.MaxValue;
                return (rank, sortLen);
            },
            baseFilter);

    public IReadOnlyList<T> GetFiltered(
        IReadOnlyList<T> source,
        string? searchTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch,
        int extraFlags,
        Func<T, string, (int Rank, int SortLen)> rankEvaluator,
        Func<T, bool>? baseFilter = null)
        => GetFilteredCore(source, searchTerm, caseSensitive, matchWholeWord, exactMatch, extraFlags, searchPredicate: null, rankEvaluator, baseFilter);

    private IReadOnlyList<T> GetFilteredCore(
        IReadOnlyList<T> source,
        string? searchTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch,
        int extraFlags,
        Func<T, string, bool>? searchPredicate,
        Func<T, string, (int Rank, int SortLen)>? rankEvaluator,
        Func<T, bool>? baseFilter)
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

        if (hasSearch && rankEvaluator != null)
        {
            var ranked = new List<(T Item, int Rank, int SortLen, int Index)>();
            for (int i = 0; i < source.Count; i++)
            {
                var item = source[i];
                if (baseFilter != null && !baseFilter(item))
                    continue;

                var eval = rankEvaluator(item, normalizedTerm);
                if (eval.Rank != SchemaObjectSearchHelper.RankNoMatch)
                    ranked.Add((item, eval.Rank, eval.SortLen, i));
            }

            if (ranked.Count > 1)
            {
                ranked.Sort(static (a, b) =>
                {
                    int c = a.Rank.CompareTo(b.Rank);
                    if (c != 0) return c;
                    c = a.SortLen.CompareTo(b.SortLen);
                    if (c != 0) return c;
                    return a.Index.CompareTo(b.Index);
                });
            }

            if (_filtered.Capacity < ranked.Count)
                _filtered.Capacity = ranked.Count;

            for (int i = 0; i < ranked.Count; i++)
                _filtered.Add(ranked[i].Item);

            return _filtered;
        }

        for (int i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (baseFilter != null && !baseFilter(item))
                continue;
            if (!hasSearch || (searchPredicate != null && searchPredicate(item, normalizedTerm)))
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
