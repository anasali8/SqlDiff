using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SqlDiff.Core.Models;

namespace SqlDiff.Core.Comparison;

internal sealed class SchemaComparer
{
    private static readonly HashSet<string> BuiltInSchemas = new(StringComparer.OrdinalIgnoreCase)
    {
        "dbo", "sys", "guest", "INFORMATION_SCHEMA"
    };

    private readonly DiffOptions _options;

    public SchemaComparer(DiffOptions options)
    {
        _options = options;
    }

    public MigrationPlan Compare(DatabaseModel oldModel, DatabaseModel newModel, DiffResult result)
    {
        var plan = new MigrationPlan();

        CompareSchemas(oldModel, newModel, plan, result);
        CompareNamedSqlObjects(
            oldModel.UserDefinedTypes,
            newModel.UserDefinedTypes,
            DiffCategory.UserDefinedType,
            "user-defined type",
            t => t.RawSql,
            t => t.NormalizedSql,
            onCreate: (t, isRecreated) => plan.TypesToCreate.Add((t, isRecreated)),
            onDrop: t => plan.TypesToDrop.Add(t),
            modifyWarningFactory: name => _options.CommentOutDestructiveChanges
                ? $"User-defined type {name.FullName} was modified; DROP/CREATE TYPE has been commented out (Safe Mode)."
                : $"User-defined type {name.FullName} was modified. Dropping a UDT fails if referenced by columns or procedures.",
            result);
        CompareNamedSqlObjects(
            oldModel.Sequences,
            newModel.Sequences,
            DiffCategory.Sequence,
            "sequence",
            s => s.RawSql,
            s => s.NormalizedSql,
            onCreate: (s, _) => plan.SequencesToCreate.Add(s),
            onDrop: s => plan.SequencesToDrop.Add(s),
            modifyWarningFactory: name => $"Sequence {name.FullName} changed; recreating it will reset its current value.",
            result);

        CompareTables(oldModel, newModel, plan, result);
        CompareProgrammableObjects(oldModel.Functions, newModel.Functions, DiffCategory.Function, plan, result);
        CompareProgrammableObjects(oldModel.Views, newModel.Views, DiffCategory.View, plan, result);
        CompareProgrammableObjects(oldModel.Procedures, newModel.Procedures, DiffCategory.Procedure, plan, result);
        CompareProgrammableObjects(oldModel.Triggers, newModel.Triggers, DiffCategory.Trigger, plan, result);

        return plan;
    }

    private static void CompareSchemas(DatabaseModel oldModel, DatabaseModel newModel, MigrationPlan plan, DiffResult result)
    {
        var existingOldSchemas = CollectReferencedSchemas(oldModel);
        existingOldSchemas.UnionWith(oldModel.Schemas.Keys);

        foreach (var schema in newModel.Schemas.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (BuiltInSchemas.Contains(schema.Name) || oldModel.Schemas.ContainsKey(schema.Name))
                continue;

            plan.SchemasToCreate.Add(schema);
            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.Schema,
                ChangeType = ChangeType.Added,
                ObjectName = SqlObjectName.Quote(schema.Name),
                Description = $"Create schema {SqlObjectName.Quote(schema.Name)}",
                NewDefinition = schema.RawSql
            });
        }

        // Detect schemas referenced implicitly by new objects without an explicit CREATE SCHEMA
        var referencedNewSchemas = CollectReferencedSchemas(newModel);
        foreach (var s in referencedNewSchemas.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (BuiltInSchemas.Contains(s) || existingOldSchemas.Contains(s) || newModel.Schemas.ContainsKey(s))
                continue;

            plan.ImplicitSchemasToEnsure.Add(s);
            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.Schema,
                ChangeType = ChangeType.Added,
                ObjectName = SqlObjectName.Quote(s),
                Description = $"Ensure schema {SqlObjectName.Quote(s)} exists"
            });
        }
    }

    private static HashSet<string> CollectReferencedSchemas(DatabaseModel model)
    {
        var schemas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in model.Tables.Keys) schemas.Add(t.Schema);
        foreach (var v in model.Views.Keys) schemas.Add(v.Schema);
        foreach (var p in model.Procedures.Keys) schemas.Add(p.Schema);
        foreach (var f in model.Functions.Keys) schemas.Add(f.Schema);
        return schemas;
    }

    private static void CompareNamedSqlObjects<T>(
        Dictionary<SqlObjectName, T> oldDict,
        Dictionary<SqlObjectName, T> newDict,
        DiffCategory category,
        string label,
        Func<T, string> getRawSql,
        Func<T, string> getNormalizedSql,
        Action<T, bool> onCreate,
        Action<T> onDrop,
        Func<SqlObjectName, string> modifyWarningFactory,
        DiffResult result)
    {
        foreach (var (name, newObj) in newDict.OrderBy(k => k.Key))
        {
            if (!oldDict.TryGetValue(name, out var oldObj))
            {
                onCreate(newObj, false);
                result.Changes.Add(new DiffItem
                {
                    Category = category,
                    ChangeType = ChangeType.Added,
                    ObjectName = name.FullName,
                    Description = $"Create {label} {name.FullName}",
                    NewDefinition = getRawSql(newObj)
                });
            }
            else if (!string.Equals(getNormalizedSql(oldObj), getNormalizedSql(newObj), StringComparison.Ordinal))
            {
                onDrop(oldObj);
                onCreate(newObj, true);
                result.Changes.Add(new DiffItem
                {
                    Category = category,
                    ChangeType = ChangeType.Modified,
                    Severity = DiffSeverity.Warning,
                    ObjectName = name.FullName,
                    Description = $"Recreate modified {label} {name.FullName}",
                    OldDefinition = getRawSql(oldObj),
                    NewDefinition = getRawSql(newObj)
                });
                result.Warnings.Add(new DiffWarning
                {
                    ObjectName = name.FullName,
                    Message = modifyWarningFactory(name)
                });
            }
        }

        foreach (var (name, oldObj) in oldDict.OrderBy(k => k.Key))
        {
            if (!newDict.ContainsKey(name))
            {
                onDrop(oldObj);
                result.Changes.Add(new DiffItem
                {
                    Category = category,
                    ChangeType = ChangeType.Removed,
                    Severity = DiffSeverity.Warning,
                    ObjectName = name.FullName,
                    Description = $"Drop {label} {name.FullName}",
                    OldDefinition = getRawSql(oldObj)
                });
            }
        }
    }

    private void CompareTables(DatabaseModel oldModel, DatabaseModel newModel, MigrationPlan plan, DiffResult result)
    {
        var droppedTables = new HashSet<SqlObjectName>();
        var pkOrReferencedColumnsAltered = new Dictionary<SqlObjectName, HashSet<string>>();

        // 1. New tables
        foreach (var (tableName, newTable) in newModel.Tables.OrderBy(k => k.Key))
        {
            if (oldModel.Tables.ContainsKey(tableName))
                continue;

            plan.TablesToCreate.Add(newTable);
            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.Table,
                ChangeType = ChangeType.Added,
                ObjectName = tableName.FullName,
                Description = $"Create table {tableName.FullName} ({newTable.Columns.Count} columns)",
                NewDefinition = newTable.RawCreateSql
            });

            foreach (var idx in newTable.Indexes)
                plan.IndexesToCreate.Add((tableName, idx));

            foreach (var fk in newTable.ForeignKeys)
                plan.ForeignKeysToAdd.Add((tableName, fk));
        }

        // 2. Removed tables
        foreach (var (tableName, oldTable) in oldModel.Tables.OrderBy(k => k.Key))
        {
            if (newModel.Tables.ContainsKey(tableName))
                continue;

            droppedTables.Add(tableName);
            plan.TablesToDrop.Add(oldTable);
            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.Table,
                ChangeType = ChangeType.Removed,
                Severity = DiffSeverity.Destructive,
                ObjectName = tableName.FullName,
                Description = $"Drop table {tableName.FullName}",
                OldDefinition = oldTable.RawCreateSql
            });

            result.Warnings.Add(new DiffWarning
            {
                ObjectName = tableName.FullName,
                Severity = DiffSeverity.Destructive,
                Message = _options.CommentOutDestructiveChanges
                    ? $"Table {tableName.FullName} was removed; DROP TABLE has been commented out (Safe Mode)."
                    : $"Table {tableName.FullName} will be permanently dropped with all its data!"
            });
        }

        // 3. Modified tables
        foreach (var (tableName, newTable) in newModel.Tables.OrderBy(k => k.Key))
        {
            if (!oldModel.Tables.TryGetValue(tableName, out var oldTable))
                continue;

            CompareExistingTable(oldTable, newTable, plan, result, pkOrReferencedColumnsAltered);
        }

        // 4. Handle incoming Foreign Keys from OTHER tables that reference dropped tables or altered referenced columns
        var alreadyDroppedFks = new HashSet<string>(
            plan.ForeignKeysToDrop.Select(x => $"{x.Table.UnbracketedFullName}::{x.ForeignKey.GetEffectiveName(x.Table)}"),
            StringComparer.OrdinalIgnoreCase);

        var alreadyAddedFks = new HashSet<string>(
            plan.ForeignKeysToAdd.Select(x => $"{x.Table.UnbracketedFullName}::{x.ForeignKey.GetEffectiveName(x.Table)}"),
            StringComparer.OrdinalIgnoreCase);

        foreach (var (sourceTableName, oldSourceTable) in oldModel.Tables)
        {
            if (droppedTables.Contains(sourceTableName))
                continue;

            foreach (var fk in oldSourceTable.ForeignKeys)
            {
                bool targetsDroppedTable = droppedTables.Contains(fk.ReferencedTable);
                bool targetsAlteredCol = pkOrReferencedColumnsAltered.TryGetValue(fk.ReferencedTable, out var alteredCols) &&
                    (fk.ReferencedColumns.Any(alteredCols.Contains) ||
                     (fk.ReferencedColumns.Count == 0 && alteredCols.Count > 0));

                if (!targetsDroppedTable && !targetsAlteredCol)
                    continue;

                var fkKey = $"{sourceTableName.UnbracketedFullName}::{fk.GetEffectiveName(sourceTableName)}";
                if (alreadyDroppedFks.Add(fkKey))
                    plan.ForeignKeysToDrop.Add((sourceTableName, fk));

                if (!targetsDroppedTable &&
                    newModel.Tables.TryGetValue(sourceTableName, out var newSourceTable))
                {
                    var matchingNewFk = FindConstraintMatch(fk, newSourceTable.ForeignKeys, f => f.Name, f => f.Signature);
                    if (matchingNewFk is not null)
                    {
                        var addKey = $"{sourceTableName.UnbracketedFullName}::{matchingNewFk.GetEffectiveName(sourceTableName)}";
                        if (alreadyAddedFks.Add(addKey))
                            plan.ForeignKeysToAdd.Add((sourceTableName, matchingNewFk));
                    }
                }
            }
        }
    }

    private void CompareExistingTable(
        TableModel oldTable,
        TableModel newTable,
        MigrationPlan plan,
        DiffResult result,
        Dictionary<SqlObjectName, HashSet<string>> pkOrReferencedColumnsAltered)
    {
        var tableName = newTable.Name;
        var alterPlan = new TableAlterPlan { TableName = tableName };
        var alteredColumnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var droppedColumnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addedColumnsWithInlineDefault = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A. Columns: Added & Modified
        foreach (var newCol in newTable.Columns)
        {
            var oldCol = oldTable.GetColumn(newCol.Name);
            if (oldCol is null)
            {
                var inlineDefault = newTable.DefaultConstraints
                    .FirstOrDefault(d => string.Equals(d.ColumnName, newCol.Name, StringComparison.OrdinalIgnoreCase));

                if (inlineDefault is not null)
                    addedColumnsWithInlineDefault.Add(newCol.Name);

                bool warnNotNull = !newCol.IsNullable && inlineDefault is null && !newCol.IsIdentity && !newCol.IsComputed;
                alterPlan.ColumnsToAdd.Add((newCol, inlineDefault));
                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.Column,
                    ChangeType = ChangeType.Added,
                    Severity = warnNotNull ? DiffSeverity.Warning : DiffSeverity.Info,
                    ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(newCol.Name)}",
                    Description = $"Add column {SqlObjectName.Quote(newCol.Name)} ({newCol.FormatTypeAndNullability()})",
                    NewDefinition = newCol.FormatTypeAndNullability()
                });

                if (warnNotNull)
                {
                    result.Warnings.Add(new DiffWarning
                    {
                        ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(newCol.Name)}",
                        Message = $"Adding NOT NULL column {SqlObjectName.Quote(newCol.Name)} without a DEFAULT to existing table {tableName.FullName} will fail if the table already contains rows."
                    });
                }
            }
            else if (ColumnsDiffer(oldCol, newCol))
            {
                alteredColumnNames.Add(newCol.Name);

                bool identityChanged = oldCol.IsIdentity != newCol.IsIdentity ||
                                       (oldCol.IsIdentity && newCol.IsIdentity &&
                                        (!string.Equals(oldCol.IdentitySeed ?? "1", newCol.IdentitySeed ?? "1", StringComparison.OrdinalIgnoreCase) ||
                                         !string.Equals(oldCol.IdentityIncrement ?? "1", newCol.IdentityIncrement ?? "1", StringComparison.OrdinalIgnoreCase)));

                bool computedChanged = oldCol.IsComputed != newCol.IsComputed ||
                                       (oldCol.IsComputed && newCol.IsComputed &&
                                        (!string.Equals(oldCol.NormalizedComputedExpression, newCol.NormalizedComputedExpression, StringComparison.Ordinal) ||
                                         oldCol.IsPersisted != newCol.IsPersisted));

                if (identityChanged)
                {
                    alterPlan.ColumnsToAlter.Add(new ColumnAlterAction
                    {
                        OldColumn = oldCol,
                        NewColumn = newCol,
                        RequiresRebuild = true,
                        RebuildReason = "SQL Server cannot add, remove, or modify IDENTITY via ALTER COLUMN. Manual table rebuild is required."
                    });
                    result.Warnings.Add(new DiffWarning
                    {
                        ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(newCol.Name)}",
                        Severity = DiffSeverity.Warning,
                        Message = $"IDENTITY property changed on {tableName.FullName}.{SqlObjectName.Quote(newCol.Name)}. Manual table rebuild is required."
                    });
                }
                else if (computedChanged)
                {
                    alterPlan.ColumnsToAlter.Add(new ColumnAlterAction
                    {
                        OldColumn = oldCol,
                        NewColumn = newCol,
                        IsComputedRebuild = true
                    });
                }
                else
                {
                    alterPlan.ColumnsToAlter.Add(new ColumnAlterAction
                    {
                        OldColumn = oldCol,
                        NewColumn = newCol
                    });

                    if (oldCol.IsNullable && !newCol.IsNullable)
                    {
                        result.Warnings.Add(new DiffWarning
                        {
                            ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(newCol.Name)}",
                            Message = $"Column {tableName.FullName}.{SqlObjectName.Quote(newCol.Name)} changed from NULL to NOT NULL. Ensure no NULL values exist before running."
                        });
                    }
                }

                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.Column,
                    ChangeType = ChangeType.Modified,
                    Severity = (identityChanged || (oldCol.IsNullable && !newCol.IsNullable))
                        ? DiffSeverity.Warning
                        : DiffSeverity.Info,
                    ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(newCol.Name)}",
                    Description = $"Alter column {SqlObjectName.Quote(newCol.Name)}: {oldCol.FormatTypeAndNullability()} -> {newCol.FormatTypeAndNullability()}",
                    OldDefinition = oldCol.FormatTypeAndNullability(),
                    NewDefinition = newCol.FormatTypeAndNullability()
                });
            }
        }

        // B. Columns: Removed
        foreach (var oldCol in oldTable.Columns)
        {
            if (newTable.GetColumn(oldCol.Name) is not null)
                continue;

            droppedColumnNames.Add(oldCol.Name);
            alterPlan.ColumnsToDrop.Add(oldCol);
            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.Column,
                ChangeType = ChangeType.Removed,
                Severity = DiffSeverity.Destructive,
                ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(oldCol.Name)}",
                Description = $"Drop column {SqlObjectName.Quote(oldCol.Name)}",
                OldDefinition = oldCol.FormatTypeAndNullability()
            });

            result.Warnings.Add(new DiffWarning
            {
                ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(oldCol.Name)}",
                Severity = DiffSeverity.Destructive,
                Message = _options.CommentOutDestructiveChanges
                    ? $"Column {tableName.FullName}.{SqlObjectName.Quote(oldCol.Name)} was removed; DROP COLUMN has been commented out (Safe Mode)."
                    : $"Column {tableName.FullName}.{SqlObjectName.Quote(oldCol.Name)} will be permanently dropped."
            });
        }

        if (alterPlan.ColumnsToAdd.Count > 0 || alterPlan.ColumnsToAlter.Count > 0 || alterPlan.ColumnsToDrop.Count > 0)
            plan.TablesToAlter.Add(alterPlan);

        var affectedColumns = new HashSet<string>(alteredColumnNames, StringComparer.OrdinalIgnoreCase);
        affectedColumns.UnionWith(droppedColumnNames);

        // C. Primary Key
        ComparePrimaryKey(oldTable, newTable, affectedColumns, pkOrReferencedColumnsAltered, plan, result);

        if (affectedColumns.Count > 0)
        {
            if (!pkOrReferencedColumnsAltered.TryGetValue(tableName, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                pkOrReferencedColumnsAltered[tableName] = set;
            }
            set.UnionWith(affectedColumns);
        }

        // D. Unique Constraints
        CompareTableConstraintSet(
            tableName,
            oldTable.UniqueConstraints,
            newTable.UniqueConstraints,
            DiffCategory.UniqueConstraint,
            "unique constraint",
            getName: u => u.Name,
            getEffectiveName: u => u.GetEffectiveName(tableName),
            getSignature: u => u.Signature,
            getDefinition: u => u.Signature,
            touchesAffected: u => u.Columns.Any(c => affectedColumns.Contains(c.Name)),
            onDrop: u => plan.KeysToDrop.Add((tableName, u)),
            onAdd: u => plan.KeysToAdd.Add((tableName, u)),
            result: result);

        // E. Default Constraints
        CompareDefaultConstraints(tableName, oldTable.DefaultConstraints, newTable.DefaultConstraints, addedColumnsWithInlineDefault, droppedColumnNames, plan, result);

        // F. Check Constraints (whole-word token match to avoid substring false positives like "ID" in "ISVALID")
        CompareTableConstraintSet(
            tableName,
            oldTable.CheckConstraints,
            newTable.CheckConstraints,
            DiffCategory.CheckConstraint,
            "check constraint",
            getName: c => c.Name,
            getEffectiveName: c => c.GetEffectiveName(tableName),
            getSignature: c => c.Signature,
            getDefinition: c => c.Expression,
            touchesAffected: c => ExpressionReferencesAnyColumn(c.NormalizedExpression, affectedColumns),
            onDrop: c => plan.ChecksToDrop.Add((tableName, c)),
            onAdd: c => plan.ChecksToAdd.Add((tableName, c)),
            result: result);

        // G. Indexes
        CompareIndexes(tableName, oldTable.Indexes, newTable.Indexes, affectedColumns, plan, result);

        // H. Foreign Keys
        CompareTableConstraintSet(
            tableName,
            oldTable.ForeignKeys,
            newTable.ForeignKeys,
            DiffCategory.ForeignKey,
            "foreign key",
            getName: f => f.Name,
            getEffectiveName: f => f.GetEffectiveName(tableName),
            getSignature: f => f.Signature,
            getDefinition: f => f.Signature,
            touchesAffected: f => f.Columns.Any(affectedColumns.Contains),
            onDrop: f => plan.ForeignKeysToDrop.Add((tableName, f)),
            onAdd: f => plan.ForeignKeysToAdd.Add((tableName, f)),
            result: result);
    }

    private static void ComparePrimaryKey(
        TableModel oldTable,
        TableModel newTable,
        HashSet<string> affectedColumns,
        Dictionary<SqlObjectName, HashSet<string>> pkOrReferencedColumnsAltered,
        MigrationPlan plan,
        DiffResult result)
    {
        var tableName = newTable.Name;
        bool pkChanged = !KeyConstraintsEqual(oldTable.PrimaryKey, newTable.PrimaryKey);
        bool pkTouchesAltered = oldTable.PrimaryKey is not null &&
                                oldTable.PrimaryKey.Columns.Any(c => affectedColumns.Contains(c.Name));

        if (!pkChanged && !pkTouchesAltered)
            return;

        if (oldTable.PrimaryKey is not null)
        {
            plan.KeysToDrop.Add((tableName, oldTable.PrimaryKey));
            if (!pkOrReferencedColumnsAltered.TryGetValue(tableName, out var refSet))
            {
                refSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                pkOrReferencedColumnsAltered[tableName] = refSet;
            }
            foreach (var c in oldTable.PrimaryKey.Columns) refSet.Add(c.Name);
        }

        if (newTable.PrimaryKey is not null)
            plan.KeysToAdd.Add((tableName, newTable.PrimaryKey));

        if (pkChanged)
        {
            var changeType = oldTable.PrimaryKey is null
                ? ChangeType.Added
                : newTable.PrimaryKey is null
                    ? ChangeType.Removed
                    : ChangeType.Modified;

            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.PrimaryKey,
                ChangeType = changeType,
                Severity = changeType == ChangeType.Added ? DiffSeverity.Info : DiffSeverity.Warning,
                ObjectName = $"{tableName.FullName} ({(newTable.PrimaryKey ?? oldTable.PrimaryKey)!.GetEffectiveName(tableName)})",
                Description = $"{changeType} Primary Key on {tableName.FullName}",
                OldDefinition = oldTable.PrimaryKey?.Signature,
                NewDefinition = newTable.PrimaryKey?.Signature
            });
        }
    }

    private static bool ExpressionReferencesAnyColumn(string normalizedExpr, HashSet<string> columns)
    {
        foreach (var col in columns)
        {
            if (Regex.IsMatch(normalizedExpr, $@"\b{Regex.Escape(col.ToUpperInvariant())}\b"))
                return true;
        }
        return false;
    }

    private static bool ColumnsDiffer(ColumnModel a, ColumnModel b)
    {
        if (a.IsComputed != b.IsComputed) return true;
        if (a.IsComputed)
        {
            return !string.Equals(a.NormalizedComputedExpression, b.NormalizedComputedExpression, StringComparison.Ordinal)
                || a.IsPersisted != b.IsPersisted
                || (a.IsPersisted && a.IsNullable != b.IsNullable);
        }

        return !string.Equals(a.NormalizedDataType, b.NormalizedDataType, StringComparison.OrdinalIgnoreCase)
            || a.IsNullable != b.IsNullable
            || a.IsIdentity != b.IsIdentity
            || (a.IsIdentity && (!string.Equals(a.IdentitySeed ?? "1", b.IdentitySeed ?? "1", StringComparison.OrdinalIgnoreCase)
                              || !string.Equals(a.IdentityIncrement ?? "1", b.IdentityIncrement ?? "1", StringComparison.OrdinalIgnoreCase)))
            || !string.Equals(a.Collation ?? string.Empty, b.Collation ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            || a.IsSparse != b.IsSparse
            || a.IsRowGuidCol != b.IsRowGuidCol;
    }

    private static bool KeyConstraintsEqual(KeyConstraintModel? a, KeyConstraintModel? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        return string.Equals(a.Signature, b.Signature, StringComparison.OrdinalIgnoreCase);
    }

    private static void CompareTableConstraintSet<T>(
        SqlObjectName tableName,
        List<T> oldItems,
        List<T> newItems,
        DiffCategory category,
        string label,
        Func<T, string?> getName,
        Func<T, string> getEffectiveName,
        Func<T, string> getSignature,
        Func<T, string> getDefinition,
        Func<T, bool> touchesAffected,
        Action<T> onDrop,
        Action<T> onAdd,
        DiffResult result) where T : class
    {
        var matchedNew = new HashSet<T>();

        foreach (var oldItem in oldItems)
        {
            var match = FindConstraintMatch(oldItem, newItems.Where(n => !matchedNew.Contains(n)), getName, getSignature);
            bool touchesAltered = touchesAffected(oldItem);

            if (match is null)
            {
                onDrop(oldItem);
                var name = getEffectiveName(oldItem);
                result.Changes.Add(new DiffItem
                {
                    Category = category,
                    ChangeType = ChangeType.Removed,
                    ObjectName = $"{tableName.FullName} ({name})",
                    Description = $"Drop {label} {name}",
                    OldDefinition = getDefinition(oldItem)
                });
            }
            else
            {
                matchedNew.Add(match);
                bool changed = !string.Equals(getSignature(oldItem), getSignature(match), StringComparison.OrdinalIgnoreCase);
                if (changed || touchesAltered)
                {
                    onDrop(oldItem);
                    onAdd(match);
                    if (changed)
                    {
                        var name = getEffectiveName(match);
                        result.Changes.Add(new DiffItem
                        {
                            Category = category,
                            ChangeType = ChangeType.Modified,
                            ObjectName = $"{tableName.FullName} ({name})",
                            Description = $"Modify {label} {name}",
                            OldDefinition = getDefinition(oldItem),
                            NewDefinition = getDefinition(match)
                        });
                    }
                }
            }
        }

        foreach (var newItem in newItems.Where(n => !matchedNew.Contains(n)))
        {
            onAdd(newItem);
            var name = getEffectiveName(newItem);
            result.Changes.Add(new DiffItem
            {
                Category = category,
                ChangeType = ChangeType.Added,
                ObjectName = $"{tableName.FullName} ({name})",
                Description = $"Add {label} {name}",
                NewDefinition = getDefinition(newItem)
            });
        }
    }

    private static T? FindConstraintMatch<T>(
        T target,
        IEnumerable<T> candidates,
        Func<T, string?> getName,
        Func<T, string> getSignature) where T : class
    {
        var list = candidates.ToList();
        var targetName = getName(target);
        if (!string.IsNullOrWhiteSpace(targetName))
        {
            var byName = list.FirstOrDefault(c => string.Equals(getName(c), targetName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
                return byName;
        }
        var targetSig = getSignature(target);
        return list.FirstOrDefault(c => string.Equals(getSignature(c), targetSig, StringComparison.OrdinalIgnoreCase));
    }

    private void CompareDefaultConstraints(
        SqlObjectName tableName,
        List<DefaultConstraintModel> oldDefaults,
        List<DefaultConstraintModel> newDefaults,
        HashSet<string> addedColumnsWithInlineDefault,
        HashSet<string> droppedColumnNames,
        MigrationPlan plan,
        DiffResult result)
    {
        var oldByCol = oldDefaults.ToDictionary(d => d.ColumnName, StringComparer.OrdinalIgnoreCase);
        var newByCol = newDefaults.ToDictionary(d => d.ColumnName, StringComparer.OrdinalIgnoreCase);

        foreach (var (colName, oldDef) in oldByCol)
        {
            if (!newByCol.TryGetValue(colName, out var newDef))
            {
                if (droppedColumnNames.Contains(colName) && _options.CommentOutDestructiveChanges)
                    continue;

                plan.DefaultsToDrop.Add((tableName, oldDef));
                if (!droppedColumnNames.Contains(colName))
                {
                    result.Changes.Add(new DiffItem
                    {
                        Category = DiffCategory.DefaultConstraint,
                        ChangeType = ChangeType.Removed,
                        ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(colName)}",
                        Description = $"Drop default constraint on {SqlObjectName.Quote(colName)}",
                        OldDefinition = oldDef.Expression
                    });
                }
            }
            else if (!string.Equals(oldDef.NormalizedExpression, newDef.NormalizedExpression, StringComparison.OrdinalIgnoreCase))
            {
                plan.DefaultsToDrop.Add((tableName, oldDef));
                plan.DefaultsToAdd.Add((tableName, newDef));
                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.DefaultConstraint,
                    ChangeType = ChangeType.Modified,
                    ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(colName)}",
                    Description = $"Update default on {SqlObjectName.Quote(colName)}: {oldDef.Expression} -> {newDef.Expression}",
                    OldDefinition = oldDef.Expression,
                    NewDefinition = newDef.Expression
                });
            }
        }

        foreach (var (colName, newDef) in newByCol)
        {
            if (oldByCol.ContainsKey(colName) || addedColumnsWithInlineDefault.Contains(colName))
                continue;

            plan.DefaultsToAdd.Add((tableName, newDef));
            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.DefaultConstraint,
                ChangeType = ChangeType.Added,
                ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(colName)}",
                Description = $"Add default constraint ({newDef.Expression}) on {SqlObjectName.Quote(colName)}",
                NewDefinition = newDef.Expression
            });
        }
    }

    private static void CompareIndexes(
        SqlObjectName tableName,
        List<IndexModel> oldIndexes,
        List<IndexModel> newIndexes,
        HashSet<string> affectedColumns,
        MigrationPlan plan,
        DiffResult result)
    {
        var oldByName = oldIndexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var newByName = newIndexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (name, oldIdx) in oldByName)
        {
            bool touchesAltered = oldIdx.Columns.Any(c => affectedColumns.Contains(c.Name)) ||
                                  oldIdx.IncludeColumns.Any(affectedColumns.Contains);

            if (!newByName.TryGetValue(name, out var newIdx))
            {
                plan.IndexesToDrop.Add((tableName, oldIdx));
                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.Index,
                    ChangeType = ChangeType.Removed,
                    ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(name)}",
                    Description = $"Drop index {SqlObjectName.Quote(name)} on {tableName.FullName}",
                    OldDefinition = oldIdx.Signature
                });
            }
            else
            {
                bool changed = !string.Equals(oldIdx.Signature, newIdx.Signature, StringComparison.OrdinalIgnoreCase);
                if (changed || touchesAltered)
                {
                    plan.IndexesToDrop.Add((tableName, oldIdx));
                    plan.IndexesToCreate.Add((tableName, newIdx));
                    if (changed)
                    {
                        result.Changes.Add(new DiffItem
                        {
                            Category = DiffCategory.Index,
                            ChangeType = ChangeType.Modified,
                            ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(name)}",
                            Description = $"Recreate modified index {SqlObjectName.Quote(name)} on {tableName.FullName}",
                            OldDefinition = oldIdx.Signature,
                            NewDefinition = newIdx.Signature
                        });
                    }
                }
            }
        }

        foreach (var (name, newIdx) in newByName)
        {
            if (oldByName.ContainsKey(name))
                continue;

            plan.IndexesToCreate.Add((tableName, newIdx));
            result.Changes.Add(new DiffItem
            {
                Category = DiffCategory.Index,
                ChangeType = ChangeType.Added,
                ObjectName = $"{tableName.FullName}.{SqlObjectName.Quote(name)}",
                Description = $"Create index {SqlObjectName.Quote(name)} on {tableName.FullName}",
                NewDefinition = newIdx.Signature
            });
        }
    }

    private static void CompareProgrammableObjects(
        Dictionary<SqlObjectName, ProgrammableObjectModel> oldDict,
        Dictionary<SqlObjectName, ProgrammableObjectModel> newDict,
        DiffCategory category,
        MigrationPlan plan,
        DiffResult result)
    {
        foreach (var (name, newObj) in newDict.OrderBy(k => k.Key))
        {
            if (!oldDict.TryGetValue(name, out var oldObj))
            {
                plan.ProgrammableObjectsToCreateOrAlter.Add(newObj);
                result.Changes.Add(new DiffItem
                {
                    Category = category,
                    ChangeType = ChangeType.Added,
                    ObjectName = name.FullName,
                    Description = $"Create {category.ToString().ToLowerInvariant()} {name.FullName}",
                    NewDefinition = newObj.RawSql
                });
            }
            else if (!string.Equals(oldObj.NormalizedBody, newObj.NormalizedBody, StringComparison.Ordinal))
            {
                plan.ProgrammableObjectsToCreateOrAlter.Add(newObj);
                result.Changes.Add(new DiffItem
                {
                    Category = category,
                    ChangeType = ChangeType.Modified,
                    ObjectName = name.FullName,
                    Description = $"Alter {category.ToString().ToLowerInvariant()} {name.FullName}",
                    OldDefinition = oldObj.RawSql,
                    NewDefinition = newObj.RawSql
                });
            }
        }

        foreach (var (name, oldObj) in oldDict.OrderBy(k => k.Key))
        {
            if (!newDict.ContainsKey(name))
            {
                plan.ProgrammableObjectsToDrop.Add(oldObj);
                result.Changes.Add(new DiffItem
                {
                    Category = category,
                    ChangeType = ChangeType.Removed,
                    Severity = DiffSeverity.Warning,
                    ObjectName = name.FullName,
                    Description = $"Drop {category.ToString().ToLowerInvariant()} {name.FullName}",
                    OldDefinition = oldObj.RawSql
                });
            }
        }
    }
}
