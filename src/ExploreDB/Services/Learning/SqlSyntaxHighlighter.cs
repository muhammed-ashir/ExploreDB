using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ExploreDB.Services.Learning
{
    public static class SqlSyntaxHighlighter
    {
        private static readonly HashSet<string> ControlFlowKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "IF", "ELSE", "WHILE", "BREAK", "CONTINUE", "BEGIN", "END",
            "TRY", "CATCH", "THROW", "RAISERROR", "RETURN", "PRINT",
            "EXEC", "EXECUTE", "GOTO", "WAITFOR", "GO"
        };

        private static readonly HashSet<string> BuiltInFunctions = new(StringComparer.OrdinalIgnoreCase)
        {
            "SUM", "COUNT", "AVG", "MIN", "MAX", "STDEV", "VAR",
            "COALESCE", "ISNULL", "NULLIF", "IIF", "CHOOSE",
            "CAST", "CONVERT", "TRY_CAST", "TRY_CONVERT", "PARSE", "TRY_PARSE",
            "ROW_NUMBER", "RANK", "DENSE_RANK", "NTILE",
            "LAG", "LEAD", "FIRST_VALUE", "LAST_VALUE",
            "STRING_SPLIT", "STRING_AGG", "OPENJSON", "JSON_VALUE", "JSON_QUERY",
            "YEAR", "MONTH", "DAY", "DATEADD", "DATEDIFF", "DATEDIFF_BIG",
            "DATENAME", "DATEPART", "GETDATE", "GETUTCDATE", "SYSDATETIME", "EOMONTH",
            "CONCAT", "CONCAT_WS", "REPLICATE", "SUBSTRING", "REPLACE", "TRIM",
            "LTRIM", "RTRIM", "UPPER", "LOWER", "LEN", "DATALENGTH", "CHARINDEX", "STUFF",
            "GROUPING", "GROUPING_ID", "ERROR_NUMBER", "ERROR_MESSAGE", "ERROR_LINE",
            "ERROR_SEVERITY", "ERROR_STATE", "XACT_STATE",
            "OBJECT_SCHEMA_NAME", "OBJECT_NAME", "OBJECTPROPERTY", "OBJECT_ID", "DB_ID", "DB_NAME",
            "ABS", "CEILING", "FLOOR", "ROUND", "CHECKSUM", "NEWID", "NEWSEQUENTIALID",
            "GENERATE_SERIES", "APPROX_COUNT_DISTINCT", "SCOPE_IDENTITY"
        };

        private static readonly HashSet<string> ContextualAndTypeKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "OVER", "PARTITION", "OUTPUT", "INCLUDE", "OFFSET", "FETCH", "NEXT", "ONLY",
            "ROWS", "RANGE", "UNBOUNDED", "PRECEDING", "FOLLOWING", "CURRENT", "ROW",
            "ROLLUP", "CUBE", "SETS", "APPLY", "MERGE", "USING", "MATCHED",
            "HOLDLOCK", "UPDLOCK", "NOLOCK", "NOWAIT", "MAXRECURSION", "RECOMPILE",
            "OPTIMIZE", "UNKNOWN", "FORCE", "NOCOUNT", "XACT_ABORT", "STATISTICS", "IO", "TIME",
            "TRAN", "TRANSACTION", "INSERTED", "DELETED",
            "INT", "BIGINT", "SMALLINT", "TINYINT", "BIT", "DECIMAL", "NUMERIC", "MONEY",
            "FLOAT", "REAL", "CHAR", "VARCHAR", "NCHAR", "NVARCHAR", "TEXT", "NTEXT",
            "DATE", "DATETIME", "DATETIME2", "SMALLDATETIME", "DATETIMEOFFSET", "UNIQUEIDENTIFIER",
            "VARBINARY", "BINARY", "XML"
        };

        private static readonly HashSet<string> DirectionalFunctionNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "LEFT", "RIGHT"
        };

        public static string HighlightToHtml(string? sql)
        {
            if (string.IsNullOrEmpty(sql))
                return string.Empty;

            var parser = new TSql160Parser(initialQuotedIdentifiers: true);
            using var reader = new StringReader(sql);
            var tokens = parser.GetTokenStream(reader, out _);

            if (tokens == null || tokens.Count == 0)
                return WebUtility.HtmlEncode(sql);

            var sb = new StringBuilder(sql.Length * 2);
            int cursor = 0;

            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (token.TokenType == TSqlTokenType.EndOfFile || string.IsNullOrEmpty(token.Text))
                    continue;

                if (token.Offset > cursor && token.Offset <= sql.Length)
                {
                    sb.Append(WebUtility.HtmlEncode(sql.Substring(cursor, token.Offset - cursor)));
                    cursor = token.Offset;
                }

                string encoded = WebUtility.HtmlEncode(token.Text);
                string? cssClass = ClassifyToken(tokens, i);

                if (cssClass != null)
                {
                    sb.Append("<span class=\"").Append(cssClass).Append("\">").Append(encoded).Append("</span>");
                }
                else
                {
                    sb.Append(encoded);
                }

                cursor = Math.Max(cursor, token.Offset + token.Text.Length);
            }

            if (cursor < sql.Length)
            {
                sb.Append(WebUtility.HtmlEncode(sql.Substring(cursor)));
            }

            return sb.ToString();
        }

        private static string? ClassifyToken(IList<TSqlParserToken> tokens, int index)
        {
            var token = tokens[index];
            var text = token.Text;

            switch (token.TokenType)
            {
                case TSqlTokenType.WhiteSpace:
                    return null;

                case TSqlTokenType.SingleLineComment:
                case TSqlTokenType.MultilineComment:
                    return "sql-comment";

                case TSqlTokenType.AsciiStringLiteral:
                case TSqlTokenType.UnicodeStringLiteral:
                    return "sql-string";

                case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                    return text.StartsWith('\'') || text.StartsWith("N'", StringComparison.OrdinalIgnoreCase)
                        ? "sql-string"
                        : null;

                case TSqlTokenType.Integer:
                case TSqlTokenType.Numeric:
                case TSqlTokenType.Real:
                case TSqlTokenType.HexLiteral:
                case TSqlTokenType.Money:
                    return "sql-number";

                case TSqlTokenType.Variable:
                    return "sql-variable";

                case TSqlTokenType.QuotedIdentifier:
                    return text.StartsWith("#", StringComparison.Ordinal) ? "sql-variable" : null;

                case TSqlTokenType.Identifier:
                    if (text.StartsWith("#", StringComparison.Ordinal))
                        return "sql-variable";
                    if (ControlFlowKeywords.Contains(text))
                        return "sql-control";
                    if (BuiltInFunctions.Contains(text))
                        return "sql-function";
                    if (ContextualAndTypeKeywords.Contains(text))
                        return "sql-keyword";
                    return null;

                default:
                    if (IsWordToken(text))
                    {
                        if (DirectionalFunctionNames.Contains(text) && IsFollowedByOpenParen(tokens, index))
                            return "sql-function";
                        if (ControlFlowKeywords.Contains(text))
                            return "sql-control";
                        if (BuiltInFunctions.Contains(text))
                            return "sql-function";
                        return "sql-keyword";
                    }

                    return null;
            }
        }

        private static bool IsWordToken(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            char first = text[0];
            return char.IsLetter(first) || first == '_';
        }

        private static bool IsFollowedByOpenParen(IList<TSqlParserToken> tokens, int index)
        {
            for (int i = index + 1; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.TokenType == TSqlTokenType.WhiteSpace ||
                    t.TokenType == TSqlTokenType.SingleLineComment ||
                    t.TokenType == TSqlTokenType.MultilineComment)
                {
                    continue;
                }

                return t.TokenType == TSqlTokenType.LeftParenthesis;
            }

            return false;
        }
    }
}
