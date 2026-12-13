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

            return name.Contains(trimmedTerm, cmp) ||
                   (hasSchema && schema.Contains(trimmedTerm, cmp));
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
        return col.Contains(trimmedTerm, cmp);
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
