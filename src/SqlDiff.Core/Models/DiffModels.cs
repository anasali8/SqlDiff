using System.Collections.Generic;
using System.Linq;

namespace SqlDiff.Core.Models;

public enum SqlServerVersion
{
    /// <summary>
    /// SQL Server 2016 SP1 and later (supports DROP ... IF EXISTS and CREATE OR ALTER).
    /// </summary>
    SqlServer2016OrLater,

    /// <summary>
    /// SQL Server 2012 / 2014 compatible (uses IF EXISTS / OBJECT_ID / TYPE_ID checks and DROP + CREATE).
    /// </summary>
    SqlServer2012Or2014
}

public sealed class DiffOptions
{
    /// <summary>
    /// Target SQL Server engine compatibility for generated DDL statements.
    /// </summary>
    public SqlServerVersion TargetVersion { get; set; } = SqlServerVersion.SqlServer2016OrLater;

    /// <summary>
    /// When true (Safe Mode), destructive statements (DROP TABLE, DROP COLUMN, DELETE rows)
    /// are emitted as SQL comments instead of active statements.
    /// </summary>
    public bool CommentOutDestructiveChanges { get; set; } = true;

    /// <summary>
    /// Wraps the generated migration script in a transaction (SET XACT_ABORT ON / BEGIN TRANSACTION / COMMIT).
    /// Note: batches containing GO cannot span a single TRY/CATCH, so each batch is guarded cleanly.
    /// </summary>
    public bool WrapInTransaction { get; set; } = true;

    /// <summary>
    /// Uses CREATE OR ALTER for Views, Procedures, Functions, and Triggers (SQL Server 2016 SP1+).
    /// When false, emits IF OBJECT_ID(...) DROP ... followed by CREATE ...
    /// </summary>
    public bool UseCreateOrAlter { get; set; } = true;

    /// <summary>
    /// Compares INSERT seed data statements found in old and new scripts and generates INSERT/UPDATE/DELETE statements.
    /// </summary>
    public bool IncludeDataDiff { get; set; } = true;

    /// <summary>
    /// When true and a table has a primary key, guards generated INSERT statements with IF NOT EXISTS (...).
    /// </summary>
    public bool IdempotentDataInserts { get; set; } = false;

    /// <summary>
    /// Normalizes whitespace and SQL comments when comparing programmable object bodies and expressions.
    /// </summary>
    public bool IgnoreWhitespaceAndComments { get; set; } = true;

    /// <summary>
    /// Includes a readable summary banner at the top of the generated migration script.
    /// </summary>
    public bool IncludeHeaderSummary { get; set; } = true;

    /// <summary>
    /// Default schema assumed when an object name does not specify one.
    /// </summary>
    public string DefaultSchema { get; set; } = "dbo";
}

public enum ChangeType
{
    Added,
    Modified,
    Removed
}

public enum DiffCategory
{
    Schema,
    UserDefinedType,
    Sequence,
    Table,
    Column,
    PrimaryKey,
    UniqueConstraint,
    ForeignKey,
    CheckConstraint,
    DefaultConstraint,
    Index,
    View,
    Procedure,
    Function,
    Trigger,
    Data
}

public enum DiffSeverity
{
    Info,
    Warning,
    Destructive
}

public sealed class DiffItem
{
    public required DiffCategory Category { get; init; }
    public required ChangeType ChangeType { get; init; }
    public DiffSeverity Severity { get; init; } = DiffSeverity.Info;
    public required string ObjectName { get; init; }
    public required string Description { get; init; }
    public string? OldDefinition { get; init; }
    public string? NewDefinition { get; init; }
}

public sealed class DiffWarning
{
    public required string ObjectName { get; init; }
    public required string Message { get; init; }
    public DiffSeverity Severity { get; init; } = DiffSeverity.Warning;
}

public sealed class ScriptParseError
{
    public required string Source { get; init; }
    public int Line { get; init; }
    public int Column { get; init; }
    public required string Message { get; init; }

    public override string ToString() => $"[{Source}] Line {Line}, Col {Column}: {Message}";
}

public sealed class DiffResult
{
    public string MigrationScript { get; set; } = string.Empty;
    public List<DiffItem> Changes { get; } = new();
    public List<DiffWarning> Warnings { get; } = new();
    public List<ScriptParseError> ParseErrors { get; } = new();

    public bool HasChanges => Changes.Count > 0;
    public bool HasParseErrors => ParseErrors.Count > 0;
    public int AddedCount => Changes.Count(c => c.ChangeType == ChangeType.Added);
    public int ModifiedCount => Changes.Count(c => c.ChangeType == ChangeType.Modified);
    public int RemovedCount => Changes.Count(c => c.ChangeType == ChangeType.Removed);
    public int DataChangesCount => Changes.Count(c => c.Category == DiffCategory.Data);
}
