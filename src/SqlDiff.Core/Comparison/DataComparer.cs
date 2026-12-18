using System;
using System.Collections.Generic;
using System.Linq;
using SqlDiff.Core.Models;

namespace SqlDiff.Core.Comparison;

internal sealed class DataComparer
{
    private readonly DiffOptions _options;

    public DataComparer(DiffOptions options)
    {
        _options = options;
    }

    public void Compare(DatabaseModel oldModel, DatabaseModel newModel, MigrationPlan plan, DiffResult result)
    {
        if (!_options.IncludeDataDiff)
            return;

        var allDataTables = new HashSet<SqlObjectName>(oldModel.TableData.Keys);
        allDataTables.UnionWith(newModel.TableData.Keys);

        if (allDataTables.Count == 0)
            return;

        // Order tables topologically by Foreign Key dependencies (parent before child)
        var orderedTables = TopologicalSortTables(allDataTables, newModel.Tables);

        foreach (var tableName in orderedTables)
        {
            oldModel.TableData.TryGetValue(tableName, out var oldData);
            newModel.TableData.TryGetValue(tableName, out var newData);

            // If table was dropped in schema, skip generating row deletes for it
            if (!newModel.Tables.ContainsKey(tableName) && oldModel.Tables.ContainsKey(tableName))
                continue;

            newModel.Tables.TryGetValue(tableName, out var tableSchema);
            if (tableSchema is null)
                oldModel.Tables.TryGetValue(tableName, out tableSchema);

            var oldRows = oldData?.Rows ?? new List<DataRowModel>();
            var newRows = newData?.Rows ?? new List<DataRowModel>();

            var keyColumns = ResolveKeyColumns(tableSchema, oldRows, newRows);
            var tablePlan = new TableDataDiffPlan
            {
                TableName = tableName,
                TableSchema = tableSchema,
                KeyColumns = keyColumns
            };

            if (keyColumns.Count > 0)
                CompareByKey(tableName, keyColumns, oldRows, newRows, tablePlan, result);
            else
                CompareByFullRow(tableName, oldRows, newRows, tablePlan, result);

            if (tablePlan.RowsToInsert.Count > 0 || tablePlan.RowsToUpdate.Count > 0 || tablePlan.RowsToDelete.Count > 0)
            {
                plan.DataChanges.Add(tablePlan);
            }
        }
    }

    private static List<string> ResolveKeyColumns(TableModel? tableSchema, List<DataRowModel> oldRows, List<DataRowModel> newRows)
    {
        if (tableSchema?.PrimaryKey is null || tableSchema.PrimaryKey.Columns.Count == 0)
            return new List<string>();

        var pkCols = tableSchema.PrimaryKey.Columns.Select(c => c.Name).ToList();

        // Only match by PK if every row in old & new actually supplies all PK columns
        bool allHavePk = oldRows.Concat(newRows).All(r => pkCols.All(pk => r.Values.ContainsKey(pk)));
        return allHavePk ? pkCols : new List<string>();
    }

    private void CompareByKey(
        SqlObjectName tableName,
        List<string> keyColumns,
        List<DataRowModel> oldRows,
        List<DataRowModel> newRows,
        TableDataDiffPlan tablePlan,
        DiffResult result)
    {
        var oldByKey = new Dictionary<string, DataRowModel>(StringComparer.Ordinal);
        foreach (var r in oldRows)
            oldByKey[r.BuildKey(keyColumns)] = r;

        var newByKey = new Dictionary<string, DataRowModel>(StringComparer.Ordinal);
        foreach (var r in newRows)
            newByKey[r.BuildKey(keyColumns)] = r;

        var keySet = new HashSet<string>(keyColumns, StringComparer.OrdinalIgnoreCase);

        foreach (var newRow in newRows)
        {
            var key = newRow.BuildKey(keyColumns);
            if (!oldByKey.TryGetValue(key, out var oldRow))
            {
                tablePlan.RowsToInsert.Add(newRow);
                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.Data,
                    ChangeType = ChangeType.Added,
                    ObjectName = tableName.FullName,
                    Description = $"Insert row into {tableName.FullName} ({FormatKeyLabel(newRow, keyColumns)})"
                });
            }
            else
            {
                var changedCols = new List<string>();
                foreach (var col in newRow.Columns)
                {
                    if (keySet.Contains(col))
                        continue;

                    var newVal = newRow.Values[col];
                    if (!oldRow.Values.TryGetValue(col, out var oldVal) ||
                        !string.Equals(oldVal.NormalizedValue, newVal.NormalizedValue, StringComparison.Ordinal))
                    {
                        changedCols.Add(col);
                    }
                }

                if (changedCols.Count > 0)
                {
                    tablePlan.RowsToUpdate.Add(new DataRowUpdate
                    {
                        NewRow = newRow,
                        ChangedColumns = changedCols
                    });

                    result.Changes.Add(new DiffItem
                    {
                        Category = DiffCategory.Data,
                        ChangeType = ChangeType.Modified,
                        ObjectName = tableName.FullName,
                        Description = $"Update row in {tableName.FullName} ({FormatKeyLabel(newRow, keyColumns)}): {string.Join(", ", changedCols)}"
                    });
                }
            }
        }

        foreach (var oldRow in oldRows)
        {
            var key = oldRow.BuildKey(keyColumns);
            if (!newByKey.ContainsKey(key))
            {
                tablePlan.RowsToDelete.Add(oldRow);
                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.Data,
                    ChangeType = ChangeType.Removed,
                    Severity = DiffSeverity.Destructive,
                    ObjectName = tableName.FullName,
                    Description = $"Delete row from {tableName.FullName} ({FormatKeyLabel(oldRow, keyColumns)})"
                });
            }
        }

        if (tablePlan.RowsToDelete.Count > 0 && _options.CommentOutDestructiveChanges)
        {
            result.Warnings.Add(new DiffWarning
            {
                ObjectName = tableName.FullName,
                Severity = DiffSeverity.Destructive,
                Message = $"{tablePlan.RowsToDelete.Count} row DELETE statement(s) for {tableName.FullName} were commented out (Safe Mode)."
            });
        }
    }

    private void CompareByFullRow(
        SqlObjectName tableName,
        List<DataRowModel> oldRows,
        List<DataRowModel> newRows,
        TableDataDiffPlan tablePlan,
        DiffResult result)
    {
        var oldCounts = new Dictionary<string, Queue<DataRowModel>>(StringComparer.Ordinal);
        foreach (var row in oldRows)
        {
            var sig = row.BuildFullRowSignature();
            if (!oldCounts.TryGetValue(sig, out var queue))
            {
                queue = new Queue<DataRowModel>();
                oldCounts[sig] = queue;
            }
            queue.Enqueue(row);
        }

        foreach (var newRow in newRows)
        {
            var sig = newRow.BuildFullRowSignature();
            if (oldCounts.TryGetValue(sig, out var queue) && queue.Count > 0)
            {
                queue.Dequeue();
            }
            else
            {
                tablePlan.RowsToInsert.Add(newRow);
                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.Data,
                    ChangeType = ChangeType.Added,
                    ObjectName = tableName.FullName,
                    Description = $"Insert row into {tableName.FullName} (matched by full row; no PK)"
                });
            }
        }

        foreach (var remainingQueue in oldCounts.Values)
        {
            while (remainingQueue.Count > 0)
            {
                var oldRow = remainingQueue.Dequeue();
                tablePlan.RowsToDelete.Add(oldRow);
                result.Changes.Add(new DiffItem
                {
                    Category = DiffCategory.Data,
                    ChangeType = ChangeType.Removed,
                    Severity = DiffSeverity.Destructive,
                    ObjectName = tableName.FullName,
                    Description = $"Delete row from {tableName.FullName} (matched by full row; no PK)"
                });
            }
        }

        if (tablePlan.RowsToDelete.Count > 0 && _options.CommentOutDestructiveChanges)
        {
            result.Warnings.Add(new DiffWarning
            {
                ObjectName = tableName.FullName,
                Severity = DiffSeverity.Destructive,
                Message = $"{tablePlan.RowsToDelete.Count} row DELETE statement(s) for {tableName.FullName} were commented out (Safe Mode)."
            });
        }
    }

    private static string FormatKeyLabel(DataRowModel row, List<string> keyColumns) =>
        string.Join(", ", keyColumns.Select(k => $"{k} = {row.Values[k].RawSql}"));

    private static List<SqlObjectName> TopologicalSortTables(
        HashSet<SqlObjectName> tableNames,
        Dictionary<SqlObjectName, TableModel> tables)
    {
        var visited = new HashSet<SqlObjectName>();
        var visiting = new HashSet<SqlObjectName>();
        var ordered = new List<SqlObjectName>();

        void Visit(SqlObjectName name)
        {
            if (visited.Contains(name) || visiting.Contains(name))
                return;

            visiting.Add(name);

            if (tables.TryGetValue(name, out var table))
            {
                foreach (var fk in table.ForeignKeys)
                {
                    if (fk.ReferencedTable != name && tableNames.Contains(fk.ReferencedTable))
                        Visit(fk.ReferencedTable);
                }
            }

            visiting.Remove(name);
            visited.Add(name);
            ordered.Add(name);
        }

        foreach (var name in tableNames.OrderBy(n => n))
            Visit(name);

        return ordered;
    }
}
