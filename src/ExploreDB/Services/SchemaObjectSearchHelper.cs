using System;

namespace ExploreDB.Services;

/// <summary>
/// Shared schema-aware search matcher for database object explorers (tables, views, procedures, functions, types).
/// Supports unqualified names, schema-only filters, and schema-qualified queries such as
/// <c>dbo.Name</c>, <c>[dbo].[Name]</c>, <c>dbo.[Name]</c>, <c>[dbo].Name</c>, and <c>[Name]</c>.
/// </summary>
public static class SchemaObjectSearchHelper
{
    private static readonly char[] QualifiedOrBracketChars = ['.', '[', ']'];

    public const int RankExact = 0;
    public const int RankStartsWith = 1;
    public const int RankTokenStartsWith = 2;
    public const int RankContains = 3;
    public const int RankSchemaOrCrossToken = 4;
    public const int RankNoMatch = int.MaxValue;

    public static bool Matches(
        string? objectName,
        string? schemaName,
        string? searchTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
            return true;

        return MatchesTrimmed(objectName, schemaName, searchTerm.Trim(), caseSensitive, matchWholeWord, exactMatch);
    }

    public static bool MatchesTrimmed(
        string? objectName,
        string? schemaName,
        string trimmedTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        if (string.IsNullOrEmpty(trimmedTerm))
            return true;

        string name = objectName ?? string.Empty;
        string schema = schemaName ?? string.Empty;
        bool hasSchema = !string.IsNullOrEmpty(schema);
        StringComparison cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        // Fast zero-allocation path when search query has no schema separators or brackets
        if (trimmedTerm.IndexOfAny(QualifiedOrBracketChars) < 0)
        {
            if (exactMatch)
            {
                return string.Equals(name, trimmedTerm, cmp) ||
                       (hasSchema && string.Equals(schema, trimmedTerm, cmp));
            }

            if (matchWholeWord)
            {
                return ContainsWholeWordCandidate(name, trimmedTerm, cmp) ||
                       (hasSchema && ContainsWholeWordCandidate(schema, trimmedTerm, cmp));
            }

            if (name.Contains(trimmedTerm, cmp) ||
                (hasSchema && schema.Contains(trimmedTerm, cmp)))
            {
                return true;
            }

            return ContainsWhitespace(trimmedTerm) &&
                   MatchesAllTokens(name, schema, hasSchema, trimmedTerm, cmp, out _);
        }

        if (exactMatch)
        {
            if (string.Equals(name, trimmedTerm, cmp) ||
                string.Equals($"[{name}]", trimmedTerm, cmp))
                return true;

            if (!hasSchema)
                return false;

            return string.Equals(schema, trimmedTerm, cmp) ||
                   string.Equals($"[{schema}]", trimmedTerm, cmp) ||
                   string.Equals($"{schema}.{name}", trimmedTerm, cmp) ||
                   string.Equals($"[{schema}].[{name}]", trimmedTerm, cmp) ||
                   string.Equals($"{schema}.[{name}]", trimmedTerm, cmp) ||
                   string.Equals($"[{schema}].{name}", trimmedTerm, cmp);
        }

        if (matchWholeWord)
        {
            if (ContainsWholeWordCandidate(name, trimmedTerm, cmp) ||
                ContainsWholeWordCandidate($"[{name}]", trimmedTerm, cmp))
                return true;

            if (!hasSchema)
                return false;

            return ContainsWholeWordCandidate(schema, trimmedTerm, cmp) ||
                   ContainsWholeWordCandidate($"[{schema}]", trimmedTerm, cmp) ||
                   ContainsWholeWordCandidate($"{schema}.{name}", trimmedTerm, cmp) ||
                   ContainsWholeWordCandidate($"[{schema}].[{name}]", trimmedTerm, cmp) ||
                   ContainsWholeWordCandidate($"{schema}.[{name}]", trimmedTerm, cmp) ||
                   ContainsWholeWordCandidate($"[{schema}].{name}", trimmedTerm, cmp);
        }

        if (name.Contains(trimmedTerm, cmp) ||
            $"[{name}]".Contains(trimmedTerm, cmp))
            return true;

        if (!hasSchema)
            return false;

        return schema.Contains(trimmedTerm, cmp) ||
               $"[{schema}]".Contains(trimmedTerm, cmp) ||
               $"{schema}.{name}".Contains(trimmedTerm, cmp) ||
               $"[{schema}].[{name}]".Contains(trimmedTerm, cmp) ||
               $"{schema}.[{name}]".Contains(trimmedTerm, cmp) ||
               $"[{schema}].{name}".Contains(trimmedTerm, cmp);
    }

    /// <summary>
    /// Matches a column name against an already-trimmed search term.
    /// </summary>
    /// <summary>
    /// Classifies how well an object matches <paramref name="trimmedTerm"/> for relevance ordering
    /// (lower is better), or returns <see cref="RankNoMatch"/> when it does not match.
    /// </summary>
    public static int GetMatchRank(
        string? objectName,
        string? schemaName,
        string trimmedTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        if (string.IsNullOrEmpty(trimmedTerm))
            return RankExact;

        string name = objectName ?? string.Empty;
        string schema = schemaName ?? string.Empty;
        bool hasSchema = schema.Length > 0;
        StringComparison cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        if (trimmedTerm.IndexOfAny(QualifiedOrBracketChars) < 0)
        {
            if (exactMatch)
            {
                if (string.Equals(name, trimmedTerm, cmp))
                    return RankExact;
                if (hasSchema && string.Equals(schema, trimmedTerm, cmp))
                    return RankSchemaOrCrossToken;
                return RankNoMatch;
            }

            if (matchWholeWord)
            {
                if (ContainsWholeWordCandidate(name, trimmedTerm, cmp))
                {
                    if (string.Equals(name, trimmedTerm, cmp))
                        return RankExact;
                    if (name.StartsWith(trimmedTerm, cmp))
                        return RankStartsWith;
                    return RankContains;
                }

                if (hasSchema && ContainsWholeWordCandidate(schema, trimmedTerm, cmp))
                    return RankSchemaOrCrossToken;

                return RankNoMatch;
            }

            if (string.Equals(name, trimmedTerm, cmp))
                return RankExact;
            if (name.StartsWith(trimmedTerm, cmp))
                return RankStartsWith;
            if (name.Contains(trimmedTerm, cmp))
                return RankContains;
            if (hasSchema && schema.Contains(trimmedTerm, cmp))
                return RankSchemaOrCrossToken;

            if (ContainsWhitespace(trimmedTerm) &&
                MatchesAllTokens(name, schema, hasSchema, trimmedTerm, cmp, out int tokenRank))
            {
                return tokenRank;
            }

            return RankNoMatch;
        }

        if (!MatchesTrimmed(objectName, schemaName, trimmedTerm, caseSensitive, matchWholeWord, exactMatch))
            return RankNoMatch;

        ReadOnlySpan<char> nameTerm = ExtractQualifiedNameSpan(trimmedTerm.AsSpan());
        if (nameTerm.IsEmpty)
            return RankStartsWith;

        ReadOnlySpan<char> nameSpan = name.AsSpan();
        if (nameSpan.Equals(nameTerm, cmp))
            return RankExact;
        if (nameSpan.StartsWith(nameTerm, cmp))
            return RankStartsWith;
        if (nameSpan.Contains(nameTerm, cmp))
            return RankContains;

        return RankSchemaOrCrossToken;
    }

    /// <summary>
    /// Overload accepting a potentially untrimmed search term for UI dropdown sorting and filtering.
    /// </summary>
    public static int GetMatchRankForSearch(
        string? objectName,
        string? schemaName,
        string? searchTerm,
        bool caseSensitive = false,
        bool matchWholeWord = false,
        bool exactMatch = false)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
            return RankExact;

        return GetMatchRank(objectName, schemaName, searchTerm.Trim(), caseSensitive, matchWholeWord, exactMatch);
    }

    /// <summary>
    /// Evaluates match relevance across a primary object (e.g. a trigger) and an optional secondary
    /// parent object (e.g. its parent table), ensuring primary matches always outrank parent matches.
    /// </summary>
    public static (int Rank, int SortLen) GetDualMatchRank(
        string? primaryName,
        string? primarySchema,
        string? secondaryName,
        string? secondarySchema,
        string trimmedTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        int primaryRank = GetMatchRank(primaryName, primarySchema, trimmedTerm, caseSensitive, matchWholeWord, exactMatch);
        if (primaryRank != RankNoMatch)
        {
            int sortLen = primaryRank <= RankTokenStartsWith ? (primaryName?.Length ?? 0) : int.MaxValue;
            return (primaryRank, sortLen);
        }

        if (!string.IsNullOrEmpty(secondaryName))
        {
            int secondaryRank = GetMatchRank(secondaryName, secondarySchema, trimmedTerm, caseSensitive, matchWholeWord, exactMatch);
            if (secondaryRank != RankNoMatch)
            {
                int sortLen = secondaryRank <= RankTokenStartsWith ? secondaryName.Length : int.MaxValue;
                return (secondaryRank + 5, sortLen);
            }
        }

        return (RankNoMatch, int.MaxValue);
    }

    /// <summary>
    /// Filters and ranks <paramref name="source"/> by search relevance while preserving original
    /// order on ties or when <paramref name="searchTerm"/> is empty.
    /// </summary>
    public static IReadOnlyList<T> FilterAndRank<T>(
        IEnumerable<T> source,
        Func<T, string?> nameSelector,
        Func<T, string?> schemaSelector,
        string? searchTerm,
        bool caseSensitive = false,
        bool matchWholeWord = false,
        bool exactMatch = false)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
            return source as IReadOnlyList<T> ?? new List<T>(source);

        string trimmed = searchTerm.Trim();
        var scored = new List<(T Item, int Rank, int SortLen, int Index)>();
        int index = 0;

        foreach (var item in source)
        {
            string? name = nameSelector(item);
            string? schema = schemaSelector(item);
            int rank = GetMatchRank(name, schema, trimmed, caseSensitive, matchWholeWord, exactMatch);
            if (rank != RankNoMatch)
            {
                int sortLen = rank <= RankTokenStartsWith ? (name?.Length ?? 0) : int.MaxValue;
                scored.Add((item, rank, sortLen, index));
            }
            index++;
        }

        if (scored.Count > 1)
        {
            scored.Sort(static (a, b) =>
            {
                int c = a.Rank.CompareTo(b.Rank);
                if (c != 0) return c;
                c = a.SortLen.CompareTo(b.SortLen);
                if (c != 0) return c;
                return a.Index.CompareTo(b.Index);
            });
        }

        var result = new List<T>(scored.Count);
        for (int i = 0; i < scored.Count; i++)
            result.Add(scored[i].Item);
        return result;
    }

    /// <summary>
    /// Returns the highest-ranked matching item in <paramref name="source"/> without sorting the entire sequence.
    /// </summary>
    public static T? FirstBestMatch<T>(
        IEnumerable<T> source,
        Func<T, string?> nameSelector,
        Func<T, string?> schemaSelector,
        string? searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
        {
            foreach (var item in source)
                return item;
            return default;
        }

        string trimmed = searchTerm.Trim();
        T? best = default;
        bool hasBest = false;
        int bestRank = RankNoMatch;
        int bestLen = int.MaxValue;

        foreach (var item in source)
        {
            string? name = nameSelector(item);
            int rank = GetMatchRank(name, schemaSelector(item), trimmed, caseSensitive: false, matchWholeWord: false, exactMatch: false);
            if (rank == RankNoMatch)
                continue;

            int len = rank <= RankTokenStartsWith ? (name?.Length ?? 0) : int.MaxValue;
            if (!hasBest || rank < bestRank || (rank == bestRank && len < bestLen))
            {
                best = item;
                hasBest = true;
                bestRank = rank;
                bestLen = len;
                if (bestRank == RankExact)
                    break;
            }
        }

        return best;
    }

    public static bool MatchesColumnName(
        string? columnName,
        string trimmedTerm,
        bool caseSensitive,
        bool matchWholeWord,
        bool exactMatch)
    {
        if (string.IsNullOrEmpty(trimmedTerm))
            return true;

        string col = columnName ?? string.Empty;
        StringComparison cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (exactMatch) return string.Equals(col, trimmedTerm, cmp);
        if (matchWholeWord) return ContainsWholeWordCandidate(col, trimmedTerm, cmp);
        if (col.Contains(trimmedTerm, cmp)) return true;

        return ContainsWhitespace(trimmedTerm) &&
               ContainsAllTokens(col.AsSpan(), trimmedTerm.AsSpan(), cmp);
    }

    private static bool ContainsWhitespace(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsWhiteSpace(value[i]))
                return true;
        }
        return false;
    }

    private static bool MatchesAllTokens(
        string name,
        string schema,
        bool hasSchema,
        string trimmedTerm,
        StringComparison cmp,
        out int rank)
    {
        ReadOnlySpan<char> termSpan = trimmedTerm.AsSpan();
        ReadOnlySpan<char> nameSpan = name.AsSpan();
        ReadOnlySpan<char> schemaSpan = schema.AsSpan();
        bool allInName = true;
        bool startsWithFirst = false;
        bool sawToken = false;

        int i = 0;
        while (i < termSpan.Length)
        {
            while (i < termSpan.Length && char.IsWhiteSpace(termSpan[i])) i++;
            if (i >= termSpan.Length) break;

            int start = i;
            while (i < termSpan.Length && !char.IsWhiteSpace(termSpan[i])) i++;

            ReadOnlySpan<char> token = termSpan.Slice(start, i - start);
            bool inName = nameSpan.Contains(token, cmp);
            if (!sawToken)
            {
                sawToken = true;
                startsWithFirst = inName && nameSpan.StartsWith(token, cmp);
            }

            if (!inName)
            {
                allInName = false;
                if (!hasSchema || !schemaSpan.Contains(token, cmp))
                {
                    rank = RankNoMatch;
                    return false;
                }
            }
        }

        if (!sawToken)
        {
            rank = RankExact;
            return true;
        }

        rank = allInName
            ? (startsWithFirst ? RankTokenStartsWith : RankContains)
            : RankSchemaOrCrossToken;
        return true;
    }

    private static bool ContainsAllTokens(ReadOnlySpan<char> target, ReadOnlySpan<char> termSpan, StringComparison cmp)
    {
        int i = 0;
        bool sawToken = false;
        while (i < termSpan.Length)
        {
            while (i < termSpan.Length && char.IsWhiteSpace(termSpan[i])) i++;
            if (i >= termSpan.Length) break;

            int start = i;
            while (i < termSpan.Length && !char.IsWhiteSpace(termSpan[i])) i++;

            sawToken = true;
            if (!target.Contains(termSpan.Slice(start, i - start), cmp))
                return false;
        }
        return sawToken;
    }

    private static ReadOnlySpan<char> ExtractQualifiedNameSpan(ReadOnlySpan<char> span)
    {
        int dotIndex = span.LastIndexOf('.');
        if (dotIndex >= 0)
            span = span.Slice(dotIndex + 1);

        span = span.Trim();
        if (span.Length > 0 && span[0] == '[')
            span = span.Slice(1);
        if (span.Length > 0 && span[^1] == ']')
            span = span.Slice(0, span.Length - 1);

        return span.Trim();
    }

    private static bool IsBoundaryChar(char ch)
        => char.IsWhiteSpace(ch) || ch is '.' or '_' or '[' or ']';

    private static bool ContainsWholeWordCandidate(string candidate, string term, StringComparison cmp)
    {
        if (string.IsNullOrEmpty(candidate) || term.Length > candidate.Length)
            return false;

        int startIndex = 0;
        while (startIndex <= candidate.Length - term.Length)
        {
            int idx = candidate.IndexOf(term, startIndex, cmp);
            if (idx < 0)
                return false;

            bool leftOk = idx == 0 || IsBoundaryChar(candidate[idx - 1]);
            int rightPos = idx + term.Length;
            bool rightOk = rightPos == candidate.Length || IsBoundaryChar(candidate[rightPos]);

            if (leftOk && rightOk)
                return true;

            startIndex = idx + 1;
        }

        return false;
    }
}
