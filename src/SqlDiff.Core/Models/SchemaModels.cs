using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlDiff.Core.Models;

public sealed class DatabaseModel
{
    public Dictionary<string, SchemaModel> Schemas { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<SqlObjectName, UserDefinedTypeModel> UserDefinedTypes { get; } = new();
    public Dictionary<SqlObjectName, SequenceModel> Sequences { get; } = new();
    public Dictionary<SqlObjectName, TableModel> Tables { get; } = new();
    public Dictionary<SqlObjectName, ProgrammableObjectModel> Views { get; } = new();
    public Dictionary<SqlObjectName, ProgrammableObjectModel> Procedures { get; } = new();
    public Dictionary<SqlObjectName, ProgrammableObjectModel> Functions { get; } = new();
    public Dictionary<SqlObjectName, ProgrammableObjectModel> Triggers { get; } = new();
    public Dictionary<SqlObjectName, TableDataModel> TableData { get; } = new();
    public List<ScriptParseError> ParseErrors { get; } = new();
}

public sealed class SchemaModel
{
    public required string Name { get; init; }
    public string? Authorization { get; init; }
    public string RawSql { get; init; } = string.Empty;
}

public sealed class UserDefinedTypeModel
{
    public required SqlObjectName Name { get; init; }
    public string RawSql { get; init; } = string.Empty;
    public string NormalizedSql { get; init; } = string.Empty;
}

public sealed class SequenceModel
{
    public required SqlObjectName Name { get; init; }
    public string RawSql { get; init; } = string.Empty;
    public string NormalizedSql { get; init; } = string.Empty;
}

public sealed class TableModel
{
    public required SqlObjectName Name { get; init; }
    public List<ColumnModel> Columns { get; } = new();
    public KeyConstraintModel? PrimaryKey { get; set; }
    public List<KeyConstraintModel> UniqueConstraints { get; } = new();
    public List<ForeignKeyModel> ForeignKeys { get; } = new();
    public List<CheckConstraintModel> CheckConstraints { get; } = new();
    public List<DefaultConstraintModel> DefaultConstraints { get; } = new();
    public List<IndexModel> Indexes { get; } = new();
    public string RawCreateSql { get; set; } = string.Empty;

    public ColumnModel? GetColumn(string name) =>
        Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool HasIdentityColumn => Columns.Any(c => c.IsIdentity);

    public ColumnModel? IdentityColumn => Columns.FirstOrDefault(c => c.IsIdentity);
}

public sealed class ColumnModel
{
    public required string Name { get; set; }
    public required string DataType { get; set; }
    public string NormalizedDataType { get; set; } = string.Empty;
    public bool IsNullable { get; set; } = true;
    public bool IsIdentity { get; set; }
    public string? IdentitySeed { get; set; }
    public string? IdentityIncrement { get; set; }
    public string? Collation { get; set; }
    public bool IsComputed { get; set; }
    public string? ComputedExpression { get; set; }
    public string? NormalizedComputedExpression { get; set; }
    public bool IsPersisted { get; set; }
    public bool IsSparse { get; set; }
    public bool IsRowGuidCol { get; set; }
    public bool IsNotForReplication { get; set; }

    public string FormatTypeAndNullability(bool includeIdentity = true)
    {
        if (IsComputed && !string.IsNullOrWhiteSpace(ComputedExpression))
        {
            var persisted = IsPersisted ? " PERSISTED" : string.Empty;
            var nullability = IsPersisted && !IsNullable ? " NOT NULL" : string.Empty;
            return $"AS {ComputedExpression}{persisted}{nullability}";
        }

        var parts = new List<string> { DataType };
        if (!string.IsNullOrWhiteSpace(Collation))
            parts.Add($"COLLATE {Collation}");
        if (includeIdentity && IsIdentity)
        {
            var seed = string.IsNullOrWhiteSpace(IdentitySeed) ? "1" : IdentitySeed;
            var inc = string.IsNullOrWhiteSpace(IdentityIncrement) ? "1" : IdentityIncrement;
            var nfr = IsNotForReplication ? " NOT FOR REPLICATION" : string.Empty;
            parts.Add($"IDENTITY({seed}, {inc}){nfr}");
        }
        if (IsRowGuidCol)
            parts.Add("ROWGUIDCOL");
        if (IsSparse)
            parts.Add("SPARSE");

        parts.Add(IsNullable ? "NULL" : "NOT NULL");
        return string.Join(" ", parts);
    }
}

public sealed class IndexedColumnModel : IEquatable<IndexedColumnModel>
{
    public required string Name { get; init; }
    public bool IsDescending { get; init; }

    public string ToSql() => IsDescending
        ? $"{SqlObjectName.Quote(Name)} DESC"
        : $"{SqlObjectName.Quote(Name)} ASC";

    public bool Equals(IndexedColumnModel? other) =>
        other is not null &&
        string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase) &&
        IsDescending == other.IsDescending;

    public override bool Equals(object? obj) => Equals(obj as IndexedColumnModel);

    public override int GetHashCode() =>
        HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Name), IsDescending);
}

public sealed class KeyConstraintModel
{
    public string? Name { get; set; }
    public bool IsPrimaryKey { get; init; }
    public bool? IsClustered { get; init; }
    public List<IndexedColumnModel> Columns { get; init; } = new();

    public string GetEffectiveName(SqlObjectName tableName)
    {
        if (!string.IsNullOrWhiteSpace(Name))
            return Name;

        var prefix = IsPrimaryKey ? "PK" : "UQ";
        var cols = string.Join("_", Columns.Select(c => c.Name));
        return $"{prefix}_{tableName.Name}_{cols}";
    }

    public string Signature =>
        $"{(IsPrimaryKey ? "PK" : "UQ")}|{(IsClustered ?? IsPrimaryKey)}|" +
        string.Join(",", Columns.Select(c => $"{c.Name.ToUpperInvariant()}:{(c.IsDescending ? "D" : "A")}"));
}

public sealed class ForeignKeyModel
{
    public string? Name { get; set; }
    public List<string> Columns { get; init; } = new();
    public required SqlObjectName ReferencedTable { get; init; }
    public List<string> ReferencedColumns { get; init; } = new();
    public string OnDeleteAction { get; init; } = "NO ACTION";
    public string OnUpdateAction { get; init; } = "NO ACTION";
    public bool IsNotForReplication { get; init; }
    public bool IsDisabled { get; set; }

    public string GetEffectiveName(SqlObjectName tableName)
    {
        if (!string.IsNullOrWhiteSpace(Name))
            return Name;

        var cols = string.Join("_", Columns);
        return $"FK_{tableName.Name}_{ReferencedTable.Name}_{cols}";
    }

    public string Signature =>
        $"{string.Join(",", Columns.Select(c => c.ToUpperInvariant()))}->" +
        $"{ReferencedTable.UnbracketedFullName.ToUpperInvariant()}({string.Join(",", ReferencedColumns.Select(c => c.ToUpperInvariant()))})|" +
        $"DEL:{OnDeleteAction.ToUpperInvariant()}|UPD:{OnUpdateAction.ToUpperInvariant()}|NFR:{IsNotForReplication}|DIS:{IsDisabled}";
}

public sealed class CheckConstraintModel
{
    public string? Name { get; set; }
    public required string Expression { get; init; }
    public required string NormalizedExpression { get; init; }
    public bool IsNotForReplication { get; init; }
    public bool IsDisabled { get; set; }

    public string GetEffectiveName(SqlObjectName tableName, int index = 0)
    {
        if (!string.IsNullOrWhiteSpace(Name))
            return Name;

        return $"CK_{tableName.Name}_{index + 1}";
    }

    public string Signature =>
        $"{NormalizedExpression}|NFR:{IsNotForReplication}|DIS:{IsDisabled}";
}

public sealed class DefaultConstraintModel
{
    public string? Name { get; set; }
    public required string ColumnName { get; init; }
    public required string Expression { get; init; }
    public required string NormalizedExpression { get; init; }

    public string GetEffectiveName(SqlObjectName tableName)
    {
        if (!string.IsNullOrWhiteSpace(Name))
            return Name;

        return $"DF_{tableName.Name}_{ColumnName}";
    }
}

public sealed class IndexModel
{
    public required string Name { get; init; }
    public required SqlObjectName TableName { get; init; }
    public bool IsUnique { get; init; }
    public bool IsClustered { get; init; }
    public List<IndexedColumnModel> Columns { get; init; } = new();
    public List<string> IncludeColumns { get; init; } = new();
    public string? FilterPredicate { get; init; }
    public string? NormalizedFilterPredicate { get; init; }

    public string Signature =>
        $"U:{IsUnique}|C:{IsClustered}|" +
        $"COLS:{string.Join(",", Columns.Select(c => $"{c.Name.ToUpperInvariant()}:{(c.IsDescending ? "D" : "A")}"))}|" +
        $"INC:{string.Join(",", IncludeColumns.Select(c => c.ToUpperInvariant()))}|" +
        $"FLT:{NormalizedFilterPredicate ?? string.Empty}";
}

public enum ProgrammableObjectType
{
    View,
    Procedure,
    Function,
    Trigger
}

public sealed class ProgrammableObjectModel
{
    public required ProgrammableObjectType ObjectType { get; init; }
    public required SqlObjectName Name { get; init; }
    public required string RawSql { get; init; }
    public required string NormalizedBody { get; init; }
}

public sealed class TableDataModel
{
    public required SqlObjectName TableName { get; init; }
    public List<DataRowModel> Rows { get; } = new();
}

public sealed class DataRowModel
{
    public List<string> Columns { get; } = new();
    public Dictionary<string, DataValue> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string BuildKey(IEnumerable<string> keyColumns) =>
        string.Join("\u001F", keyColumns.Select(col =>
            Values.TryGetValue(col, out var val) ? val.NormalizedValue : "<MISSING>"));

    public string BuildFullRowSignature() =>
        string.Join("\u001F", Columns
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Select(c => $"{c.ToUpperInvariant()}={Values[c].NormalizedValue}"));
}

public sealed record DataValue(string RawSql, string NormalizedValue, bool IsNull);
