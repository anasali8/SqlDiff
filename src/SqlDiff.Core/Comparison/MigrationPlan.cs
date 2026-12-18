using System.Collections.Generic;
using SqlDiff.Core.Models;

namespace SqlDiff.Core.Comparison;

/// <summary>
/// Intermediate structured representation of all schema and data operations
/// required to migrate from the old database script to the new database script.
/// </summary>
internal sealed class MigrationPlan
{
    public List<SchemaModel> SchemasToCreate { get; } = new();
    public List<string> ImplicitSchemasToEnsure { get; } = new();

    public List<(UserDefinedTypeModel Type, bool IsRecreated)> TypesToCreate { get; } = new();
    public List<UserDefinedTypeModel> TypesToDrop { get; } = new();

    public List<SequenceModel> SequencesToCreate { get; } = new();
    public List<SequenceModel> SequencesToDrop { get; } = new();

    // Drops that must happen BEFORE table/column alterations
    public List<(SqlObjectName Table, ForeignKeyModel ForeignKey)> ForeignKeysToDrop { get; } = new();
    public List<(SqlObjectName Table, IndexModel Index)> IndexesToDrop { get; } = new();
    public List<(SqlObjectName Table, KeyConstraintModel Key)> KeysToDrop { get; } = new();
    public List<(SqlObjectName Table, CheckConstraintModel Check)> ChecksToDrop { get; } = new();
    public List<(SqlObjectName Table, DefaultConstraintModel Default)> DefaultsToDrop { get; } = new();

    public List<ProgrammableObjectModel> ProgrammableObjectsToDrop { get; } = new();

    // Table structure changes
    public List<TableModel> TablesToCreate { get; } = new();
    public List<TableAlterPlan> TablesToAlter { get; } = new();
    public List<TableModel> TablesToDrop { get; } = new();

    // Constraints & Indexes to add/recreate AFTER table structure changes
    public List<(SqlObjectName Table, KeyConstraintModel Key)> KeysToAdd { get; } = new();
    public List<(SqlObjectName Table, DefaultConstraintModel Default)> DefaultsToAdd { get; } = new();
    public List<(SqlObjectName Table, CheckConstraintModel Check)> ChecksToAdd { get; } = new();
    public List<(SqlObjectName Table, IndexModel Index)> IndexesToCreate { get; } = new();
    public List<(SqlObjectName Table, ForeignKeyModel ForeignKey)> ForeignKeysToAdd { get; } = new();

    // Programmable objects to create/alter (ordered: Functions -> Views -> Procedures -> Triggers)
    public List<ProgrammableObjectModel> ProgrammableObjectsToCreateOrAlter { get; } = new();

    // Data changes (DML)
    public List<TableDataDiffPlan> DataChanges { get; } = new();
}

internal sealed class TableAlterPlan
{
    public required SqlObjectName TableName { get; init; }
    public List<(ColumnModel Column, DefaultConstraintModel? InlineDefault)> ColumnsToAdd { get; } = new();
    public List<ColumnAlterAction> ColumnsToAlter { get; } = new();
    public List<ColumnModel> ColumnsToDrop { get; } = new();
}

internal sealed class ColumnAlterAction
{
    public required ColumnModel OldColumn { get; init; }
    public required ColumnModel NewColumn { get; init; }
    public bool RequiresRebuild { get; init; }
    public bool IsComputedRebuild { get; init; }
    public string? RebuildReason { get; init; }
}

internal sealed class TableDataDiffPlan
{
    public required SqlObjectName TableName { get; init; }
    public TableModel? TableSchema { get; init; }
    public List<string> KeyColumns { get; init; } = new();
    public bool HasPrimaryKey => KeyColumns.Count > 0;
    public List<DataRowModel> RowsToInsert { get; } = new();
    public List<DataRowUpdate> RowsToUpdate { get; } = new();
    public List<DataRowModel> RowsToDelete { get; } = new();
}

internal sealed class DataRowUpdate
{
    public required DataRowModel NewRow { get; init; }
    public required List<string> ChangedColumns { get; init; }
}
