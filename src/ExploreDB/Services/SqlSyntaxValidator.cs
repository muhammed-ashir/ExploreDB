using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ExploreDB.Services;

public sealed record SqlSyntaxErrorInfo(int Line, int Column, int EndLine, int EndColumn, string Message);

public static class SqlSyntaxValidator
{
    public static IReadOnlyList<SqlSyntaxErrorInfo> Validate(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return Array.Empty<SqlSyntaxErrorInfo>();

        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(sql);
        parser.Parse(reader, out IList<ParseError> parseErrors);

        if (parseErrors == null || parseErrors.Count == 0)
            return Array.Empty<SqlSyntaxErrorInfo>();

        var lines = sql.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Length == 0)
            lines = new[] { sql };

        var results = new List<SqlSyntaxErrorInfo>(parseErrors.Count);
        foreach (var err in parseErrors)
        {
            var (startLine, startCol, endLine, endCol) = ResolveErrorSpan(lines, err);
            var msg = string.IsNullOrWhiteSpace(err.Message) ? "SQL syntax error." : err.Message.Trim();
            results.Add(new SqlSyntaxErrorInfo(startLine, startCol, endLine, endCol, msg));
        }

        return results;
    }

    public static string FormatErrorSummary(IReadOnlyList<SqlSyntaxErrorInfo> errors)
    {
        if (errors == null || errors.Count == 0)
            return string.Empty;

        var first = errors[0];
        var summary = $"Line {first.Line}, Col {first.Column}: {first.Message}";
        if (errors.Count > 1)
        {
            int extra = errors.Count - 1;
            summary += $" (+{extra} more syntax {(extra == 1 ? "error" : "errors")})";
        }
        return summary;
    }

    private static (int StartLine, int StartCol, int EndLine, int EndCol) ResolveErrorSpan(string[] lines, ParseError err)
    {
        int lineIdx = Math.Clamp(err.Line - 1, 0, lines.Length - 1);
        string lineText = lines[lineIdx];
        int col = Math.Max(1, err.Column);

        if (col <= lineText.Length)
        {
            int len = MeasureTokenLength(lineText, col - 1);
            int endCol = Math.Min(lineText.Length + 1, col + Math.Max(1, len));
            return (lineIdx + 1, col, lineIdx + 1, endCol);
        }

        int targetIdx = lineIdx;
        while (targetIdx > 0 && string.IsNullOrWhiteSpace(lines[targetIdx]))
        {
            targetIdx--;
        }

        string targetLine = lines[targetIdx];
        int trimmedLen = targetLine.TrimEnd().Length;
        if (trimmedLen == 0)
        {
            return (targetIdx + 1, 1, targetIdx + 1, 2);
        }

        int startZero = trimmedLen - 1;
        if (IsTokenWordChar(targetLine[startZero]))
        {
            while (startZero > 0 && IsTokenWordChar(targetLine[startZero - 1]))
            {
                startZero--;
            }
        }

        return (targetIdx + 1, startZero + 1, targetIdx + 1, trimmedLen + 1);
    }

    private static int MeasureTokenLength(string lineText, int startIndex)
    {
        int len = lineText.Length;
        if (startIndex < 0 || startIndex >= len) return 1;

        char ch = lineText[startIndex];
        if (ch == '\'' || ((ch == 'N' || ch == 'n') && startIndex + 1 < len && lineText[startIndex + 1] == '\''))
        {
            int i = ch == '\'' ? startIndex + 1 : startIndex + 2;
            while (i < len)
            {
                if (lineText[i] == '\'')
                {
                    if (i + 1 < len && lineText[i + 1] == '\'') { i += 2; continue; }
                    return i - startIndex + 1;
                }
                i++;
            }
            return len - startIndex;
        }

        if (ch == '[' || ch == '"')
        {
            char closeChar = ch == '[' ? ']' : '"';
            int i = startIndex + 1;
            while (i < len)
            {
                if (lineText[i] == closeChar)
                {
                    if (i + 1 < len && lineText[i + 1] == closeChar) { i += 2; continue; }
                    return i - startIndex + 1;
                }
                i++;
            }
            return len - startIndex;
        }

        if (IsTokenWordChar(ch))
        {
            int i = startIndex + 1;
            while (i < len && IsTokenWordChar(lineText[i])) i++;
            return i - startIndex;
        }

        if (startIndex + 1 < len)
        {
            string two = lineText.Substring(startIndex, 2);
            if (two is "::" or "<>" or "!=" or "<=" or ">=" or "+=" or "-=" or "*=" or "/=" or "%=")
                return 2;
        }

        return 1;
    }

    private static bool IsTokenWordChar(char ch)
        => char.IsLetterOrDigit(ch) || ch == '_' || ch == '@' || ch == '#' || ch == '$';
}
