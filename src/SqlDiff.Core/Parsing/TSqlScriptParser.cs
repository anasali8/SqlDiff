using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlDiff.Core.Models;

namespace SqlDiff.Core.Parsing;

public sealed class TSqlScriptParser
{
    private readonly DiffOptions _options;

    public TSqlScriptParser(DiffOptions? options = null)
    {
        _options = options ?? new DiffOptions();
    }

    public DatabaseModel Parse(string sqlScript, string sourceName = "Script")
    {
        var model = new DatabaseModel();
        if (string.IsNullOrWhiteSpace(sqlScript))
            return model;

        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(sqlScript);
        var fragment = parser.Parse(reader, out IList<ParseError> errors);

        foreach (var err in errors)
        {
            model.ParseErrors.Add(new ScriptParseError
            {
                Source = sourceName,
                Line = err.Line,
                Column = err.Column,
                Message = err.Message
            });
        }

        if (fragment is not TSqlScript script)
            return model;

        foreach (var batch in script.Batches)
        {
            foreach (var stmt in batch.Statements)
            {
                ProcessStatement(stmt, model);
            }
        }

        return model;
    }

    private void ProcessStatement(TSqlStatement stmt, DatabaseModel model)
    {
        switch (stmt)
        {
            case CreateSchemaStatement createSchema:
                HandleCreateSchema(createSchema, model);
                break;

            case CreateTypeTableStatement createTypeTable:
                HandleCreateUserDefinedType(createTypeTable.Name, createTypeTable, model);
                break;

            case CreateTypeUddtStatement createTypeUddt:
                HandleCreateUserDefinedType(createTypeUddt.Name, createTypeUddt, model);
                break;

            case CreateSequenceStatement createSeq:
                HandleCreateSequence(createSeq, model);
                break;

            case CreateTableStatement createTable:
                HandleCreateTable(createTable, model);
                break;

            case AlterTableAddTableElementStatement alterAdd:
                HandleAlterTableAdd(alterAdd, model);
                break;

            case AlterTableAlterColumnStatement alterCol:
                HandleAlterTableAlterColumn(alterCol, model);
                break;

            case AlterTableDropTableElementStatement alterDrop:
                HandleAlterTableDrop(alterDrop, model);
                break;

            case AlterTableConstraintModificationStatement alterConstraintMod:
                HandleAlterTableConstraintMod(alterConstraintMod, model);
                break;

            case CreateIndexStatement createIndex:
                HandleCreateIndex(createIndex, model);
                break;

            case ViewStatementBody viewStmt:
                HandleProgrammableObject(ProgrammableObjectType.View, ToObjectName(viewStmt.SchemaObjectName), viewStmt, model.Views);
                break;

            case ProcedureStatementBody procStmt:
                HandleProgrammableObject(ProgrammableObjectType.Procedure, ToObjectName(procStmt.ProcedureReference.Name), procStmt, model.Procedures);
                break;

            case FunctionStatementBody funcStmt:
                HandleProgrammableObject(ProgrammableObjectType.Function, ToObjectName(funcStmt.Name), funcStmt, model.Functions);
                break;

            case TriggerStatementBody trigStmt:
                HandleProgrammableObject(ProgrammableObjectType.Trigger, ToObjectName(trigStmt.Name), trigStmt, model.Triggers);
                break;

            case InsertStatement insertStmt:
                HandleInsert(insertStmt, model);
                break;

            case DropTableStatement dropTable:
                foreach (var obj in dropTable.Objects)
                    model.Tables.Remove(ToObjectName(obj));
                break;

            case DropViewStatement dropView:
                foreach (var obj in dropView.Objects)
                    model.Views.Remove(ToObjectName(obj));
                break;

            case DropProcedureStatement dropProc:
                foreach (var obj in dropProc.Objects)
                    model.Procedures.Remove(ToObjectName(obj));
                break;

            case DropFunctionStatement dropFunc:
                foreach (var obj in dropFunc.Objects)
                    model.Functions.Remove(ToObjectName(obj));
                break;

            case DropTriggerStatement dropTrig:
                foreach (var obj in dropTrig.Objects)
                    model.Triggers.Remove(ToObjectName(obj));
                break;

            case IfStatement ifStmt:
                // Common in idempotent scripts: IF NOT EXISTS (...) BEGIN CREATE TABLE ... END
                if (ifStmt.ThenStatement is not null)
                    ProcessStatement(ifStmt.ThenStatement, model);
                break;

            case BeginEndBlockStatement blockStmt:
                if (blockStmt.StatementList is not null)
                {
                    foreach (var inner in blockStmt.StatementList.Statements)
                        ProcessStatement(inner, model);
                }
                break;
        }
    }

    private void HandleCreateSchema(CreateSchemaStatement stmt, DatabaseModel model)
    {
        var name = SqlObjectName.NormalizeIdentifier(stmt.Name.Value);
        model.Schemas[name] = new SchemaModel
        {
            Name = name,
            Authorization = stmt.Owner?.Value,
            RawSql = SqlNormalizationHelper.GetRawSql(stmt)
        };
    }

    private void HandleCreateUserDefinedType(SchemaObjectName typeName, TSqlFragment stmt, DatabaseModel model)
    {
        var name = ToObjectName(typeName);
        model.UserDefinedTypes[name] = new UserDefinedTypeModel
        {
            Name = name,
            RawSql = SqlNormalizationHelper.GetRawSql(stmt),
            NormalizedSql = SqlNormalizationHelper.NormalizeFragment(stmt, _options.IgnoreWhitespaceAndComments)
        };
    }

    private void HandleCreateSequence(CreateSequenceStatement stmt, DatabaseModel model)
    {
        var name = ToObjectName(stmt.Name);
        model.Sequences[name] = new SequenceModel
        {
            Name = name,
            RawSql = SqlNormalizationHelper.GetRawSql(stmt),
            NormalizedSql = SqlNormalizationHelper.NormalizeFragment(stmt, _options.IgnoreWhitespaceAndComments)
        };
    }

    private void HandleCreateTable(CreateTableStatement stmt, DatabaseModel model)
    {
        var tableName = ToObjectName(stmt.SchemaObjectName);
        // Ignore temp tables (#temp, ##global)
        if (tableName.Name.StartsWith('#'))
            return;

        var table = new TableModel
        {
            Name = tableName,
            RawCreateSql = SqlNormalizationHelper.GetRawSql(stmt)
        };

        if (stmt.Definition is not null)
        {
            ExtractTableDefinition(stmt.Definition, table);
        }

        model.Tables[tableName] = table;
    }

    private void HandleAlterTableAdd(AlterTableAddTableElementStatement stmt, DatabaseModel model)
    {
        var tableName = ToObjectName(stmt.SchemaObjectName);
        if (!model.Tables.TryGetValue(tableName, out var table) || stmt.Definition is null)
            return;

        bool isDisabled = stmt.ExistingRowsCheckEnforcement == ConstraintEnforcement.NoCheck;
        ExtractTableDefinition(stmt.Definition, table, markConstraintsDisabled: isDisabled);
    }

    private void HandleAlterTableAlterColumn(AlterTableAlterColumnStatement stmt, DatabaseModel model)
    {
        var tableName = ToObjectName(stmt.SchemaObjectName);
        if (!model.Tables.TryGetValue(tableName, out var table))
            return;

        var colName = SqlObjectName.NormalizeIdentifier(stmt.ColumnIdentifier.Value);
        var existing = table.GetColumn(colName);
        if (existing is null)
            return;

        if (stmt.DataType is not null)
        {
            var dataType = FormatDataType(stmt.DataType);
            existing.DataType = dataType;
            existing.NormalizedDataType = SqlNormalizationHelper.NormalizeDataType(dataType);
        }

        if (stmt.Collation is not null)
            existing.Collation = stmt.Collation.Value;

        if (stmt.AlterTableAlterColumnOption == AlterTableAlterColumnOption.Null)
            existing.IsNullable = true;
        else if (stmt.AlterTableAlterColumnOption == AlterTableAlterColumnOption.NotNull)
            existing.IsNullable = false;
    }

    private void HandleAlterTableDrop(AlterTableDropTableElementStatement stmt, DatabaseModel model)
    {
        var tableName = ToObjectName(stmt.SchemaObjectName);
        if (!model.Tables.TryGetValue(tableName, out var table))
            return;

        foreach (var element in stmt.AlterTableDropTableElements)
        {
            var name = SqlObjectName.NormalizeIdentifier(element.Name.Value);
            if (element.TableElementType == TableElementType.Column)
            {
                table.Columns.RemoveAll(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            }
            else if (element.TableElementType == TableElementType.Constraint)
            {
                if (table.PrimaryKey is not null && string.Equals(table.PrimaryKey.Name, name, StringComparison.OrdinalIgnoreCase))
                    table.PrimaryKey = null;
                table.UniqueConstraints.RemoveAll(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));
                table.ForeignKeys.RemoveAll(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                table.CheckConstraints.RemoveAll(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                table.DefaultConstraints.RemoveAll(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    private void HandleAlterTableConstraintMod(AlterTableConstraintModificationStatement stmt, DatabaseModel model)
    {
        var tableName = ToObjectName(stmt.SchemaObjectName);
        if (!model.Tables.TryGetValue(tableName, out var table))
            return;

        bool disable = stmt.ConstraintEnforcement == ConstraintEnforcement.NoCheck;
        if (stmt.All)
        {
            foreach (var fk in table.ForeignKeys) fk.IsDisabled = disable;
            foreach (var ck in table.CheckConstraints) ck.IsDisabled = disable;
            return;
        }

        foreach (var id in stmt.ConstraintNames)
        {
            var name = SqlObjectName.NormalizeIdentifier(id.Value);
            foreach (var fk in table.ForeignKeys.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
                fk.IsDisabled = disable;
            foreach (var ck in table.CheckConstraints.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                ck.IsDisabled = disable;
        }
    }

    private void ExtractTableDefinition(TableDefinition def, TableModel table, bool markConstraintsDisabled = false)
    {
        foreach (var colDef in def.ColumnDefinitions)
        {
            var col = BuildColumn(colDef, table);
            var existingIdx = table.Columns.FindIndex(c => string.Equals(c.Name, col.Name, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
                table.Columns[existingIdx] = col;
            else
                table.Columns.Add(col);
        }

        foreach (var constraint in def.TableConstraints)
        {
            AddTableConstraint(constraint, table, inlineColumnName: null, markConstraintsDisabled);
        }

        foreach (var idxDef in def.Indexes)
        {
            var index = new IndexModel
            {
                Name = SqlObjectName.NormalizeIdentifier(idxDef.Name.Value),
                TableName = table.Name,
                IsUnique = idxDef.Unique,
                IsClustered = idxDef.IndexType?.IndexTypeKind == IndexTypeKind.Clustered,
                Columns = idxDef.Columns.Select(ToIndexedColumn).ToList(),
                IncludeColumns = idxDef.IncludeColumns.Select(ExtractColumnName).ToList(),
                FilterPredicate = idxDef.FilterPredicate is not null ? SqlNormalizationHelper.GetRawSql(idxDef.FilterPredicate) : null,
                NormalizedFilterPredicate = idxDef.FilterPredicate is not null ? SqlNormalizationHelper.NormalizeExpression(idxDef.FilterPredicate) : null
            };
            UpsertIndex(table, index);
        }
    }

    private ColumnModel BuildColumn(ColumnDefinition colDef, TableModel table)
    {
        var colName = SqlObjectName.NormalizeIdentifier(colDef.ColumnIdentifier.Value);
        bool isComputed = colDef.ComputedColumnExpression is not null;
        string dataType = isComputed
            ? "COMPUTED"
            : colDef.DataType is not null
                ? FormatDataType(colDef.DataType)
                : "SQL_VARIANT";

        bool isNullable = true;
        foreach (var c in colDef.Constraints)
        {
            if (c is NullableConstraintDefinition nullDef)
                isNullable = nullDef.Nullable;
            else
                AddTableConstraint(c, table, inlineColumnName: colName, markDisabled: false);
        }

        // Inline PRIMARY KEY implies NOT NULL in SQL Server
        if (colDef.Constraints.OfType<UniqueConstraintDefinition>().Any(u => u.IsPrimaryKey))
            isNullable = false;

        // Inline DEFAULT constraint is exposed via ColumnDefinition.DefaultConstraint
        if (colDef.DefaultConstraint is not null)
        {
            AddDefaultConstraint(colDef.DefaultConstraint, table, colName);
        }

        return new ColumnModel
        {
            Name = colName,
            DataType = dataType,
            NormalizedDataType = SqlNormalizationHelper.NormalizeDataType(dataType),
            IsNullable = isNullable,
            IsIdentity = colDef.IdentityOptions is not null,
            IdentitySeed = colDef.IdentityOptions?.IdentitySeed is not null
                ? SqlNormalizationHelper.GetRawSql(colDef.IdentityOptions.IdentitySeed)
                : null,
            IdentityIncrement = colDef.IdentityOptions?.IdentityIncrement is not null
                ? SqlNormalizationHelper.GetRawSql(colDef.IdentityOptions.IdentityIncrement)
                : null,
            IsNotForReplication = colDef.IdentityOptions?.IsIdentityNotForReplication ?? false,
            Collation = colDef.Collation?.Value,
            IsComputed = isComputed,
            ComputedExpression = isComputed ? SqlNormalizationHelper.GetRawSql(colDef.ComputedColumnExpression!) : null,
            NormalizedComputedExpression = isComputed ? SqlNormalizationHelper.NormalizeExpression(colDef.ComputedColumnExpression!) : null,
            IsPersisted = colDef.IsPersisted,
            IsSparse = colDef.StorageOptions?.SparseOption == SparseColumnOption.Sparse,
            IsRowGuidCol = colDef.IsRowGuidCol
        };
    }

    private void AddTableConstraint(
        ConstraintDefinition constraint,
        TableModel table,
        string? inlineColumnName,
        bool markDisabled)
    {
        switch (constraint)
        {
            case UniqueConstraintDefinition uq:
                var columns = uq.Columns.Count > 0
                    ? uq.Columns.Select(ToIndexedColumn).ToList()
                    : inlineColumnName is not null
                        ? new List<IndexedColumnModel> { new() { Name = inlineColumnName, IsDescending = false } }
                        : new List<IndexedColumnModel>();

                var keyModel = new KeyConstraintModel
                {
                    Name = uq.ConstraintIdentifier?.Value is not null
                        ? SqlObjectName.NormalizeIdentifier(uq.ConstraintIdentifier.Value)
                        : null,
                    IsPrimaryKey = uq.IsPrimaryKey,
                    IsClustered = uq.Clustered,
                    Columns = columns
                };

                if (uq.IsPrimaryKey)
                {
                    table.PrimaryKey = keyModel;
                    // PK columns are always NOT NULL in SQL Server
                    foreach (var pkCol in columns)
                    {
                        var col = table.GetColumn(pkCol.Name);
                        if (col is not null) col.IsNullable = false;
                    }
                }
                else
                {
                    table.UniqueConstraints.Add(keyModel);
                }
                break;

            case ForeignKeyConstraintDefinition fk:
                var fkCols = fk.Columns.Count > 0
                    ? fk.Columns.Select(i => SqlObjectName.NormalizeIdentifier(i.Value)).ToList()
                    : inlineColumnName is not null
                        ? new List<string> { inlineColumnName }
                        : new List<string>();

                var refCols = fk.ReferencedTableColumns
                    .Select(i => SqlObjectName.NormalizeIdentifier(i.Value))
                    .ToList();

                table.ForeignKeys.Add(new ForeignKeyModel
                {
                    Name = fk.ConstraintIdentifier?.Value is not null
                        ? SqlObjectName.NormalizeIdentifier(fk.ConstraintIdentifier.Value)
                        : null,
                    Columns = fkCols,
                    ReferencedTable = ToObjectName(fk.ReferenceTableName),
                    ReferencedColumns = refCols,
                    OnDeleteAction = FormatDeleteUpdateAction(fk.DeleteAction),
                    OnUpdateAction = FormatDeleteUpdateAction(fk.UpdateAction),
                    IsNotForReplication = fk.NotForReplication,
                    IsDisabled = markDisabled
                });
                break;

            case CheckConstraintDefinition ck:
                table.CheckConstraints.Add(new CheckConstraintModel
                {
                    Name = ck.ConstraintIdentifier?.Value is not null
                        ? SqlObjectName.NormalizeIdentifier(ck.ConstraintIdentifier.Value)
                        : null,
                    Expression = SqlNormalizationHelper.GetRawSql(ck.CheckCondition),
                    NormalizedExpression = SqlNormalizationHelper.NormalizeExpression(ck.CheckCondition),
                    IsNotForReplication = ck.NotForReplication,
                    IsDisabled = markDisabled
                });
                break;

            case DefaultConstraintDefinition df:
                var targetCol = inlineColumnName
                    ?? (df.Column is not null ? SqlObjectName.NormalizeIdentifier(df.Column.Value) : null);
                if (!string.IsNullOrWhiteSpace(targetCol))
                {
                    AddDefaultConstraint(df, table, targetCol);
                }
                break;
        }
    }

    private static void AddDefaultConstraint(DefaultConstraintDefinition df, TableModel table, string columnName)
    {
        // Replace any existing default on the same column
        table.DefaultConstraints.RemoveAll(d => string.Equals(d.ColumnName, columnName, StringComparison.OrdinalIgnoreCase));
        table.DefaultConstraints.Add(new DefaultConstraintModel
        {
            Name = df.ConstraintIdentifier?.Value is not null
                ? SqlObjectName.NormalizeIdentifier(df.ConstraintIdentifier.Value)
                : null,
            ColumnName = columnName,
            Expression = SqlNormalizationHelper.GetRawSql(df.Expression),
            NormalizedExpression = SqlNormalizationHelper.NormalizeExpression(df.Expression)
        });
    }

    private void HandleCreateIndex(CreateIndexStatement stmt, DatabaseModel model)
    {
        var tableName = ToObjectName(stmt.OnName);
        if (!model.Tables.TryGetValue(tableName, out var table))
            return;

        var index = new IndexModel
        {
            Name = SqlObjectName.NormalizeIdentifier(stmt.Name.Value),
            TableName = tableName,
            IsUnique = stmt.Unique,
            IsClustered = stmt.Clustered == true,
            Columns = stmt.Columns.Select(ToIndexedColumn).ToList(),
            IncludeColumns = stmt.IncludeColumns.Select(ExtractColumnName).ToList(),
            FilterPredicate = stmt.FilterPredicate is not null ? SqlNormalizationHelper.GetRawSql(stmt.FilterPredicate) : null,
            NormalizedFilterPredicate = stmt.FilterPredicate is not null ? SqlNormalizationHelper.NormalizeExpression(stmt.FilterPredicate) : null
        };

        UpsertIndex(table, index);
    }

    private static void UpsertIndex(TableModel table, IndexModel index)
    {
        var existing = table.Indexes.FindIndex(i => string.Equals(i.Name, index.Name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
            table.Indexes[existing] = index;
        else
            table.Indexes.Add(index);
    }

    private void HandleProgrammableObject(
        ProgrammableObjectType type,
        SqlObjectName name,
        TSqlFragment stmt,
        Dictionary<SqlObjectName, ProgrammableObjectModel> targetDict)
    {
        targetDict[name] = new ProgrammableObjectModel
        {
            ObjectType = type,
            Name = name,
            RawSql = SqlNormalizationHelper.GetRawSql(stmt),
            NormalizedBody = SqlNormalizationHelper.NormalizeProgrammableObject(stmt, _options.IgnoreWhitespaceAndComments)
        };
    }

    private void HandleInsert(InsertStatement stmt, DatabaseModel model)
    {
        var spec = stmt.InsertSpecification;
        if (spec?.Target is not NamedTableReference targetTable)
            return;

        var tableName = ToObjectName(targetTable.SchemaObject);
        if (tableName.Name.StartsWith('#'))
            return;

        if (spec.InsertSource is not ValuesInsertSource valuesSource)
            return;

        List<string>? explicitColumns = spec.Columns.Count > 0
            ? spec.Columns.Select(ExtractColumnName).ToList()
            : null;

        model.Tables.TryGetValue(tableName, out var tableDef);
        if (explicitColumns is null && tableDef is null)
            return;

        if (!model.TableData.TryGetValue(tableName, out var tableData))
        {
            tableData = new TableDataModel { TableName = tableName };
            model.TableData[tableName] = tableData;
        }

        foreach (var rowValue in valuesSource.RowValues)
        {
            var columns = explicitColumns ?? ResolvePositionalInsertColumns(tableDef!, rowValue.ColumnValues.Count);
            if (columns is null || rowValue.ColumnValues.Count != columns.Count)
                continue;

            var dataRow = new DataRowModel();
            for (int i = 0; i < columns.Count; i++)
            {
                var colName = columns[i];
                var expr = rowValue.ColumnValues[i];
                var raw = SqlNormalizationHelper.GetRawSql(expr);
                var norm = NormalizeLiteralValue(expr);
                bool isNull = expr is NullLiteral;

                dataRow.Columns.Add(colName);
                dataRow.Values[colName] = new DataValue(raw, norm, isNull);
            }
            tableData.Rows.Add(dataRow);
        }
    }

    private static List<string>? ResolvePositionalInsertColumns(TableModel tableDef, int valueCount)
    {
        // Standard positional INSERT skips computed columns AND identity columns (when IDENTITY_INSERT is OFF)
        var nonComputedNonIdentity = tableDef.Columns
            .Where(c => !c.IsComputed && !c.IsIdentity)
            .Select(c => c.Name)
            .ToList();
        if (nonComputedNonIdentity.Count == valueCount)
            return nonComputedNonIdentity;

        // Fallback: IDENTITY_INSERT ON positional INSERT includes identity column
        var nonComputed = tableDef.Columns
            .Where(c => !c.IsComputed)
            .Select(c => c.Name)
            .ToList();
        return nonComputed.Count == valueCount ? nonComputed : null;
    }

    private static string NormalizeLiteralValue(ScalarExpression expr)
    {
        return expr switch
        {
            NullLiteral => "NULL",
            StringLiteral str => $"STR:{str.Value}",
            IntegerLiteral num => $"NUM:{num.Value.TrimStart('+')}",
            NumericLiteral dec => decimal.TryParse(dec.Value, System.Globalization.CultureInfo.InvariantCulture, out var d)
                ? $"NUM:{d.ToString("G29", System.Globalization.CultureInfo.InvariantCulture)}"
                : $"NUM:{dec.Value}",
            UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: IntegerLiteral negInt } => $"NUM:-{negInt.Value}",
            UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: NumericLiteral negDec } => $"NUM:-{negDec.Value}",
            _ => SqlNormalizationHelper.NormalizeExpression(expr)
        };
    }

    private SqlObjectName ToObjectName(SchemaObjectName schemaObject)
    {
        var schema = schemaObject.SchemaIdentifier?.Value;
        var name = schemaObject.BaseIdentifier.Value;
        return new SqlObjectName(schema, name, _options.DefaultSchema);
    }

    private static IndexedColumnModel ToIndexedColumn(ColumnWithSortOrder col)
    {
        var colName = ExtractColumnName(col.Column);
        return new IndexedColumnModel
        {
            Name = colName,
            IsDescending = col.SortOrder == SortOrder.Descending
        };
    }

    private static string ExtractColumnName(ColumnReferenceExpression colRef)
    {
        var id = colRef.MultiPartIdentifier.Identifiers.Last().Value;
        return SqlObjectName.NormalizeIdentifier(id);
    }

    private static string FormatDataType(DataTypeReference dataType)
    {
        if (dataType is SqlDataTypeReference sqlType)
        {
            var baseName = sqlType.Name.BaseIdentifier.Value.ToUpperInvariant();
            if (sqlType.Parameters.Count == 0)
                return baseName;

            var paramList = string.Join(", ", sqlType.Parameters.Select(p =>
                p is MaxLiteral ? "MAX" : p.Value));
            return $"{baseName}({paramList})";
        }

        if (dataType is ParameterizedDataTypeReference paramType)
        {
            var rawName = paramType.Name.SchemaIdentifier is not null
                ? $"{SqlObjectName.Quote(paramType.Name.SchemaIdentifier.Value)}.{SqlObjectName.Quote(paramType.Name.BaseIdentifier.Value)}"
                : SqlObjectName.Quote(paramType.Name.BaseIdentifier.Value);

            if (paramType.Parameters.Count == 0)
                return rawName;

            var paramList = string.Join(", ", paramType.Parameters.Select(p =>
                p is MaxLiteral ? "MAX" : p.Value));
            return $"{rawName}({paramList})";
        }

        return SqlNormalizationHelper.GetRawSql(dataType);
    }

    private static string FormatDeleteUpdateAction(DeleteUpdateAction action) => action switch
    {
        DeleteUpdateAction.Cascade => "CASCADE",
        DeleteUpdateAction.SetNull => "SET NULL",
        DeleteUpdateAction.SetDefault => "SET DEFAULT",
        _ => "NO ACTION"
    };
}
