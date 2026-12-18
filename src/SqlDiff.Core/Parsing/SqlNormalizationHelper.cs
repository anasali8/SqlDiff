using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlDiff.Core.Models;

namespace SqlDiff.Core.Parsing;

internal static class SqlNormalizationHelper
{
    private static readonly Regex CreateOrAlterPrefixRegex = new(
        @"^\s*CREATE\s+(?:OR\s+ALTER\s+)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string GetRawSql(TSqlFragment fragment)
    {
        if (fragment.ScriptTokenStream is null || fragment.FirstTokenIndex < 0 || fragment.LastTokenIndex < 0)
            return string.Empty;

        var sb = new StringBuilder();
        for (int i = fragment.FirstTokenIndex; i <= fragment.LastTokenIndex; i++)
        {
            sb.Append(fragment.ScriptTokenStream[i].Text);
        }
        return sb.ToString().Trim();
    }

    public static string NormalizeFragment(
        TSqlFragment fragment,
        bool ignoreWhitespaceAndComments = true,
        bool ignoreSemicolons = false)
    {
        if (!ignoreWhitespaceAndComments)
            return GetRawSql(fragment).Replace("\r\n", "\n").Trim();

        if (fragment.ScriptTokenStream is null || fragment.FirstTokenIndex < 0 || fragment.LastTokenIndex < 0)
            return string.Empty;

        var tokens = new List<string>();
        for (int i = fragment.FirstTokenIndex; i <= fragment.LastTokenIndex; i++)
        {
            var token = fragment.ScriptTokenStream[i];
            if (token.TokenType is TSqlTokenType.WhiteSpace
                or TSqlTokenType.SingleLineComment
                or TSqlTokenType.MultilineComment
                or TSqlTokenType.EndOfFile)
            {
                continue;
            }

            if (ignoreSemicolons && token.TokenType == TSqlTokenType.Semicolon)
                continue;

            tokens.Add(NormalizeToken(token));
        }

        return string.Join(" ", tokens);
    }

    /// <summary>
    /// Normalizes programmable object SQL (View/Proc/Function/Trigger) so that
    /// CREATE vs CREATE OR ALTER and optional formatting differences do not cause false diffs.
    /// </summary>
    public static string NormalizeProgrammableObject(TSqlFragment fragment, bool ignoreWhitespaceAndComments)
    {
        var normalized = NormalizeFragment(
            fragment,
            ignoreWhitespaceAndComments,
            ignoreSemicolons: ignoreWhitespaceAndComments);

        normalized = CreateOrAlterPrefixRegex.Replace(normalized, "CREATE ");
        return normalized.TrimEnd(' ', ';');
    }

    /// <summary>
    /// Normalizes a default or check expression by trimming redundant outer parentheses
    /// that SQL Server / SSMS commonly wraps around expressions (e.g. ((0)) -> 0).
    /// </summary>
    public static string NormalizeExpression(TSqlFragment fragment)
    {
        var raw = NormalizeFragment(fragment, ignoreWhitespaceAndComments: true);
        return StripRedundantOuterParentheses(raw);
    }

    public static string StripRedundantOuterParentheses(string normalizedExpr)
    {
        var s = normalizedExpr.Trim();
        while (s.StartsWith('(') && s.EndsWith(')'))
        {
            int depth = 0;
            bool wrapsEntire = true;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '(') depth++;
                else if (s[i] == ')') depth--;

                if (depth == 0 && i < s.Length - 1)
                {
                    wrapsEntire = false;
                    break;
                }
            }

            if (!wrapsEntire)
                break;

            s = s[1..^1].Trim();
        }
        return s;
    }

    public static string NormalizeDataType(string dataType)
    {
        var compact = Regex.Replace(dataType.Trim(), @"\s+", " ").ToUpperInvariant();
        compact = compact.Replace(" (", "(").Replace("( ", "(").Replace(" )", ")").Replace(" ,", ",").Replace(", ", ",");

        // Normalize common SQL Server type aliases to canonical forms
        return compact switch
        {
            "INTEGER" => "INT",
            "DEC" => "DECIMAL(18,0)",
            "DECIMAL" => "DECIMAL(18,0)",
            "NUMERIC" => "NUMERIC(18,0)",
            "BOOL" or "BOOLEAN" => "BIT",
            "CHARACTER VARYING" => "VARCHAR",
            "NATIONAL CHARACTER VARYING" => "NVARCHAR",
            "NATIONAL CHAR VARYING" => "NVARCHAR",
            "ROWVERSION" => "TIMESTAMP",
            _ => NormalizeNumericPrecisionAlias(compact)
        };
    }

    private static string NormalizeNumericPrecisionAlias(string type)
    {
        if (type.StartsWith("DEC(", StringComparison.Ordinal))
            type = "DECIMAL" + type[3..];
        if (type.StartsWith("CHARACTER VARYING(", StringComparison.Ordinal))
            type = "VARCHAR" + type[17..];
        if (type.StartsWith("NATIONAL CHARACTER VARYING(", StringComparison.Ordinal))
            type = "NVARCHAR" + type[26..];
        if (type.StartsWith("DATETIME2(7)", StringComparison.Ordinal))
            return "DATETIME2(7)";
        if (type == "DATETIME2")
            return "DATETIME2(7)";
        if (type == "DATETIMEOFFSET")
            return "DATETIMEOFFSET(7)";
        if (type == "TIME")
            return "TIME(7)";
        return type;
    }

    private static string NormalizeToken(TSqlParserToken token)
    {
        var text = token.Text ?? string.Empty;

        return token.TokenType switch
        {
            TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral => text,
            TSqlTokenType.QuotedIdentifier => SqlObjectName.NormalizeIdentifier(text).ToUpperInvariant(),
            TSqlTokenType.Identifier => text.ToUpperInvariant(),
            _ => text.ToUpperInvariant()
        };
    }

    /// <summary>
    /// Converts a CREATE/ALTER statement for a programmable object into CREATE OR ALTER or plain CREATE.
    /// </summary>
    public static string RewriteProgrammableHeader(string rawSql, bool useCreateOrAlter)
    {
        var trimmed = rawSql.Trim();
        var replacement = useCreateOrAlter ? "CREATE OR ALTER " : "CREATE ";
        var match = Regex.Match(trimmed, @"^\s*(?:CREATE\s+OR\s+ALTER|CREATE|ALTER)\s+", RegexOptions.IgnoreCase);
        if (match.Success)
            return replacement + trimmed[match.Length..];
        return trimmed;
    }
}
