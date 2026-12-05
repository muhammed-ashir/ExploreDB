using System;

namespace ExploreDB.Services;

/// <summary>
/// Shared schema-aware search matcher for database object explorers (tables, views, procedures, functions, types).
/// Supports unqualified names, schema-only filters, and schema-qualified queries such as
/// <c>dbo.Name</c>, <c>[dbo].[Name]</c>, <c>dbo.[Name]</c>, <c>[dbo].Name</c>, and <c>[Name]</c>.
/// </summary>
public static class SchemaObjectSearchHelper
{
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

        string term = searchTerm.Trim();
        string name = objectName ?? string.Empty;
        string schema = schemaName ?? string.Empty;
        StringComparison cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        string bracketName = $"[{name}]";
        bool hasSchema = !string.IsNullOrEmpty(schema);
        string plainFull = hasSchema ? $"{schema}.{name}" : name;
        string bracketFull = hasSchema ? $"[{schema}].[{name}]" : bracketName;
        string mixedFull1 = hasSchema ? $"{schema}.[{name}]" : bracketName;
        string mixedFull2 = hasSchema ? $"[{schema}].{name}" : name;

        if (exactMatch)
        {
            if (string.Equals(name, term, cmp) || string.Equals(bracketName, term, cmp))
                return true;

            if (!hasSchema)
                return false;

            return string.Equals(schema, term, cmp) ||
                   string.Equals($"[{schema}]", term, cmp) ||
                   string.Equals(plainFull, term, cmp) ||
                   string.Equals(bracketFull, term, cmp) ||
                   string.Equals(mixedFull1, term, cmp) ||
                   string.Equals(mixedFull2, term, cmp);
        }

        if (matchWholeWord)
        {
            if (ContainsWholeWordCandidate(name, term, cmp) ||
                ContainsWholeWordCandidate(bracketName, term, cmp))
                return true;

            if (!hasSchema)
                return false;

            return ContainsWholeWordCandidate(schema, term, cmp) ||
                   ContainsWholeWordCandidate($"[{schema}]", term, cmp) ||
                   ContainsWholeWordCandidate(plainFull, term, cmp) ||
                   ContainsWholeWordCandidate(bracketFull, term, cmp) ||
                   ContainsWholeWordCandidate(mixedFull1, term, cmp) ||
                   ContainsWholeWordCandidate(mixedFull2, term, cmp);
        }

        if (name.Contains(term, cmp) || bracketName.Contains(term, cmp))
            return true;

        if (!hasSchema)
            return false;

        return schema.Contains(term, cmp) ||
               $"[{schema}]".Contains(term, cmp) ||
               plainFull.Contains(term, cmp) ||
               bracketFull.Contains(term, cmp) ||
               mixedFull1.Contains(term, cmp) ||
               mixedFull2.Contains(term, cmp);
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
