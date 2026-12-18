using System;
using System.IO;
using System.Text;
using SqlDiff.Core.Comparison;
using SqlDiff.Core.Generation;
using SqlDiff.Core.Models;
using SqlDiff.Core.Parsing;

namespace SqlDiff.Core;

/// <summary>
/// Public entry point for comparing an old SQL Server script against a new SQL Server script
/// and generating a migration script that brings the old schema (and optional seed data) up to date.
/// </summary>
public sealed class SqlDiffEngine
{
    public DiffResult Compare(string oldSqlScript, string newSqlScript, DiffOptions? options = null)
    {
        options ??= new DiffOptions();
        var result = new DiffResult();

        var parser = new TSqlScriptParser(options);
        var oldModel = parser.Parse(oldSqlScript ?? string.Empty, sourceName: "Old Script");
        var newModel = parser.Parse(newSqlScript ?? string.Empty, sourceName: "New Script");

        result.ParseErrors.AddRange(oldModel.ParseErrors);
        result.ParseErrors.AddRange(newModel.ParseErrors);

        var schemaComparer = new SchemaComparer(options);
        var plan = schemaComparer.Compare(oldModel, newModel, result);

        var dataComparer = new DataComparer(options);
        dataComparer.Compare(oldModel, newModel, plan, result);

        var generator = new TSqlMigrationScriptGenerator(options);
        result.MigrationScript = generator.Generate(plan, result);

        return result;
    }

    public DiffResult CompareFiles(string oldFilePath, string newFilePath, DiffOptions? options = null)
    {
        if (!File.Exists(oldFilePath))
            throw new FileNotFoundException("Old SQL script file not found.", oldFilePath);
        if (!File.Exists(newFilePath))
            throw new FileNotFoundException("New SQL script file not found.", newFilePath);

        using var oldReader = new StreamReader(oldFilePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using var newReader = new StreamReader(newFilePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Compare(oldReader.ReadToEnd(), newReader.ReadToEnd(), options);
    }
}
