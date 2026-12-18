using System;

namespace SqlDiff.Core.Models;

/// <summary>
/// Represents a two-part SQL Server object name ([schema].[name]) with case-insensitive equality.
/// </summary>
public readonly struct SqlObjectName : IEquatable<SqlObjectName>, IComparable<SqlObjectName>
{
    public string Schema { get; }
    public string Name { get; }

    public SqlObjectName(string? schema, string name, string defaultSchema = "dbo")
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("SQL object name cannot be empty.", nameof(name));

        Schema = NormalizeIdentifier(string.IsNullOrWhiteSpace(schema) ? defaultSchema : schema);
        Name = NormalizeIdentifier(name);
    }

    public string FullName => $"[{EscapeBracket(Schema)}].[{EscapeBracket(Name)}]";

    public string UnbracketedFullName => $"{Schema}.{Name}";

    public static string NormalizeIdentifier(string identifier)
    {
        var trimmed = identifier.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
            return trimmed[1..^1].Replace("]]", "]");
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
            return trimmed[1..^1].Replace("\"\"", "\"");
        return trimmed;
    }

    public static string Quote(string identifier)
    {
        var clean = NormalizeIdentifier(identifier);
        return $"[{EscapeBracket(clean)}]";
    }

    private static string EscapeBracket(string value) => value.Replace("]", "]]");

    public bool Equals(SqlObjectName other) =>
        string.Equals(Schema, other.Schema, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is SqlObjectName other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(Schema ?? string.Empty),
            StringComparer.OrdinalIgnoreCase.GetHashCode(Name ?? string.Empty));

    public int CompareTo(SqlObjectName other)
    {
        var cmp = StringComparer.OrdinalIgnoreCase.Compare(Schema, other.Schema);
        return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(Name, other.Name);
    }

    public override string ToString() => FullName;

    public static bool operator ==(SqlObjectName left, SqlObjectName right) => left.Equals(right);
    public static bool operator !=(SqlObjectName left, SqlObjectName right) => !left.Equals(right);
}
