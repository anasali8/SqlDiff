using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlDiff.Core;
using SqlDiff.Core.Models;
using SqlDiff.Core.Parsing;
using Xunit;

namespace SqlDiff.Core.Tests;

public class SchemaDiffTests
{
    private readonly SqlDiffEngine _engine = new();

    private static void AssertValidTSql(string sql)
    {
        var parser = new TSqlScriptParser();
        var model = parser.Parse(sql, "GeneratedMigration");
        Assert.Empty(model.ParseErrors);
    }

    [Fact]
    public void IdenticalScripts_WithDifferentFormattingAndAliases_ProduceNoChanges()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Users] (
                [Id] INTEGER IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(100) NOT NULL,
                [IsActive] BIT NOT NULL CONSTRAINT [DF_Users_IsActive] DEFAULT ((1))
            );
            GO
            CREATE PROCEDURE dbo.GetUsers
            AS
            BEGIN
                -- old comment
                SELECT Id, Name FROM dbo.Users;
            END
            GO";

        const string newSql = @"
            CREATE TABLE dbo.Users (
                Id INT IDENTITY(1, 1) NOT NULL,
                Name NVARCHAR(100) NOT NULL,
                IsActive BIT NOT NULL,
                CONSTRAINT PK_Users PRIMARY KEY (Id)
            );
            GO
            ALTER TABLE [dbo].[Users] ADD CONSTRAINT [DF_Users_IsActive] DEFAULT (1) FOR [IsActive];
            GO
            CREATE OR ALTER PROCEDURE [dbo].[GetUsers]
            AS
            BEGIN
                SELECT [Id], [Name]
                FROM [dbo].[Users]
            END
            GO";

        var result = _engine.Compare(oldSql, newSql);

        Assert.False(result.HasParseErrors);
        Assert.Empty(result.Changes);
        Assert.False(result.HasChanges);
    }

    [Fact]
    public void TableAndColumnDiff_AddAlterDrop_HandlesSafeModeAndWarnings()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Products] (
                [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(50) NOT NULL,
                [Description] NVARCHAR(200) NULL,
                [LegacyCode] VARCHAR(20) NULL
            );
            CREATE TABLE [dbo].[OldLogs] (
                [LogId] INT NOT NULL PRIMARY KEY
            );";

        const string newSql = @"
            CREATE TABLE [dbo].[Products] (
                [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(150) NOT NULL,
                [Description] NVARCHAR(200) NOT NULL,
                [Price] DECIMAL(18,2) NOT NULL CONSTRAINT [DF_Products_Price] DEFAULT (0),
                [Sku] VARCHAR(50) NOT NULL
            );
            CREATE TABLE [sales].[Orders] (
                [OrderId] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [ProductId] INT NOT NULL,
                CONSTRAINT [FK_Orders_Products] FOREIGN KEY ([ProductId]) REFERENCES [dbo].[Products]([Id])
            );";

        var safeResult = _engine.Compare(oldSql, newSql, new DiffOptions { CommentOutDestructiveChanges = true });

        Assert.False(safeResult.HasParseErrors);
        Assert.True(safeResult.HasChanges);
        AssertValidTSql(safeResult.MigrationScript);

        // Implicit schema [sales] ensured
        Assert.Contains("CREATE SCHEMA [sales]", safeResult.MigrationScript);
        // New table created and FK emitted in FK phase
        Assert.Contains("CREATE TABLE [sales].[Orders]", safeResult.MigrationScript);
        Assert.Contains("ADD CONSTRAINT [FK_Orders_Products] FOREIGN KEY ([ProductId]) REFERENCES [dbo].[Products] ([Id])", safeResult.MigrationScript);
        // Column with default added inline
        Assert.Contains("ALTER TABLE [dbo].[Products] ADD [Price] DECIMAL(18, 2) NOT NULL CONSTRAINT [DF_Products_Price] DEFAULT (0);", safeResult.MigrationScript);
        // Column altered
        Assert.Contains("ALTER TABLE [dbo].[Products] ALTER COLUMN [Name] NVARCHAR(150) NOT NULL;", safeResult.MigrationScript);
        Assert.Contains("ALTER TABLE [dbo].[Products] ALTER COLUMN [Description] NVARCHAR(200) NOT NULL;", safeResult.MigrationScript);
        // Destructive statements commented out in safe mode
        Assert.Contains("-- [SAFE MODE] ALTER TABLE [dbo].[Products] DROP COLUMN [LegacyCode];", safeResult.MigrationScript);
        Assert.Contains("-- [SAFE MODE] DROP TABLE IF EXISTS [dbo].[OldLogs];", safeResult.MigrationScript);
        // Warnings emitted for NOT NULL without default, NULL->NOT NULL, and safe mode drops
        Assert.Contains(safeResult.Warnings, w => w.ObjectName.Contains("Sku"));
        Assert.Contains(safeResult.Warnings, w => w.ObjectName.Contains("Description"));

        // Non-safe mode should emit active DROP statements
        var unsafeResult = _engine.Compare(oldSql, newSql, new DiffOptions { CommentOutDestructiveChanges = false });
        AssertValidTSql(unsafeResult.MigrationScript);
        Assert.DoesNotContain("-- [SAFE MODE]", unsafeResult.MigrationScript);
        Assert.Contains("ALTER TABLE [dbo].[Products] DROP COLUMN [LegacyCode];", unsafeResult.MigrationScript);
        Assert.Contains("DROP TABLE IF EXISTS [dbo].[OldLogs];", unsafeResult.MigrationScript);
    }

    [Fact]
    public void AlteringReferencedColumn_DropsAndRecreatesDependentIndexAndForeignKey()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Categories] (
                [Code] VARCHAR(10) NOT NULL,
                CONSTRAINT [PK_Categories] PRIMARY KEY CLUSTERED ([Code])
            );
            CREATE TABLE [dbo].[Items] (
                [Id] INT NOT NULL PRIMARY KEY,
                [CategoryCode] VARCHAR(10) NOT NULL,
                CONSTRAINT [FK_Items_Categories] FOREIGN KEY ([CategoryCode]) REFERENCES [dbo].[Categories]([Code])
            );
            CREATE NONCLUSTERED INDEX [IX_Items_CategoryCode] ON [dbo].[Items]([CategoryCode]) INCLUDE ([Id]);";

        const string newSql = @"
            CREATE TABLE [dbo].[Categories] (
                [Code] VARCHAR(20) NOT NULL,
                CONSTRAINT [PK_Categories] PRIMARY KEY CLUSTERED ([Code])
            );
            CREATE TABLE [dbo].[Items] (
                [Id] INT NOT NULL PRIMARY KEY,
                [CategoryCode] VARCHAR(20) NOT NULL,
                CONSTRAINT [FK_Items_Categories] FOREIGN KEY ([CategoryCode]) REFERENCES [dbo].[Categories]([Code])
            );
            CREATE NONCLUSTERED INDEX [IX_Items_CategoryCode] ON [dbo].[Items]([CategoryCode]) INCLUDE ([Id]);";

        var result = _engine.Compare(oldSql, newSql);

        Assert.False(result.HasParseErrors);
        AssertValidTSql(result.MigrationScript);

        var script = result.MigrationScript;
        int dropFkPos = script.IndexOf("DROP CONSTRAINT IF EXISTS [FK_Items_Categories]");
        int dropIdxPos = script.IndexOf("DROP INDEX IF EXISTS [IX_Items_CategoryCode]");
        int dropPkPos = script.IndexOf("DROP CONSTRAINT IF EXISTS [PK_Categories]");
        int alterCatPos = script.IndexOf("ALTER TABLE [dbo].[Categories] ALTER COLUMN [Code] VARCHAR(20) NOT NULL;");
        int addPkPos = script.IndexOf("ALTER TABLE [dbo].[Categories] ADD CONSTRAINT [PK_Categories]");
        int addIdxPos = script.IndexOf("CREATE NONCLUSTERED INDEX [IX_Items_CategoryCode]");
        int addFkPos = script.IndexOf("ADD CONSTRAINT [FK_Items_Categories] FOREIGN KEY");

        Assert.True(dropFkPos > 0 && dropIdxPos > 0 && dropPkPos > 0);
        Assert.True(dropFkPos < alterCatPos);
        Assert.True(dropIdxPos < alterCatPos);
        Assert.True(dropPkPos < alterCatPos);
        Assert.True(alterCatPos < addPkPos);
        Assert.True(addPkPos < addFkPos);
        Assert.True(alterCatPos < addIdxPos);
    }

    [Fact]
    public void ProgrammableObjects_CreateAlterDrop_AndLegacyMode()
    {
        const string oldSql = @"
            CREATE VIEW [dbo].[vw_Old] AS SELECT 1 AS A;
            GO
            CREATE PROCEDURE [dbo].[sp_GetData] AS BEGIN SELECT 1; END
            GO
            CREATE FUNCTION [dbo].[fn_Add](@a INT, @b INT) RETURNS INT AS BEGIN RETURN @a + @b; END
            GO";

        const string newSql = @"
            CREATE PROCEDURE [dbo].[sp_GetData] AS BEGIN SELECT 2; END
            GO
            CREATE FUNCTION [dbo].[fn_Add](@a INT, @b INT) RETURNS INT AS BEGIN RETURN @a + @b; END
            GO
            CREATE VIEW [dbo].[vw_New] AS SELECT 2 AS B;
            GO";

        var modern = _engine.Compare(oldSql, newSql, new DiffOptions { UseCreateOrAlter = true });
        Assert.False(modern.HasParseErrors);
        AssertValidTSql(modern.MigrationScript);
        Assert.Contains("DROP VIEW IF EXISTS [dbo].[vw_Old];", modern.MigrationScript);
        Assert.Contains("CREATE OR ALTER PROCEDURE [dbo].[sp_GetData]", modern.MigrationScript);
        Assert.Contains("CREATE OR ALTER VIEW [dbo].[vw_New]", modern.MigrationScript);
        Assert.DoesNotContain("fn_Add", modern.MigrationScript); // Unchanged!

        var legacy = _engine.Compare(oldSql, newSql, new DiffOptions { UseCreateOrAlter = false });
        AssertValidTSql(legacy.MigrationScript);
        Assert.Contains("DROP PROCEDURE IF EXISTS [dbo].[sp_GetData];", legacy.MigrationScript);
        Assert.DoesNotContain("CREATE OR ALTER", legacy.MigrationScript);
    }

    [Fact]
    public void UnnamedDefaultConstraint_EmitsDynamicDropBlock()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Settings] (
                [Id] INT NOT NULL PRIMARY KEY,
                [RetryCount] INT NOT NULL DEFAULT (3)
            );";

        const string newSql = @"
            CREATE TABLE [dbo].[Settings] (
                [Id] INT NOT NULL PRIMARY KEY,
                [RetryCount] INT NOT NULL CONSTRAINT [DF_Settings_RetryCount] DEFAULT (5)
            );";

        var result = _engine.Compare(oldSql, newSql);

        AssertValidTSql(result.MigrationScript);
        Assert.Contains("FROM sys.default_constraints dc", result.MigrationScript);
        Assert.Contains("ADD CONSTRAINT [DF_Settings_RetryCount] DEFAULT (5) FOR [RetryCount];", result.MigrationScript);
    }

    [Fact]
    public void InvalidSql_ReportsParseErrors()
    {
        const string badSql = "CREATE TABL [dbo].[Broken] (Id INT;";
        var result = _engine.Compare(badSql, string.Empty);

        Assert.True(result.HasParseErrors);
        Assert.Equal("Old Script", result.ParseErrors[0].Source);
    }

    [Fact]
    public void SsmsGeneratedStyleScript_WithSchemaAndData_ParsesAndGeneratesValidMigration()
    {
        const string oldSql = @"
            SET ANSI_NULLS ON
            GO
            SET QUOTED_IDENTIFIER ON
            GO
            CREATE TABLE [dbo].[Status](
                [Id] [int] NOT NULL,
                [Name] [nvarchar](50) NOT NULL,
             CONSTRAINT [PK_Status] PRIMARY KEY CLUSTERED ([Id] ASC)
            ) ON [PRIMARY]
            GO
            INSERT [dbo].[Status] ([Id], [Name]) VALUES (1, N'Open')
            GO
            INSERT [dbo].[Status] ([Id], [Name]) VALUES (2, N'Closed')
            GO";

        const string newSql = @"
            SET ANSI_NULLS ON
            GO
            SET QUOTED_IDENTIFIER ON
            GO
            CREATE TABLE [dbo].[Status](
                [Id] [int] NOT NULL,
                [Name] [nvarchar](100) NOT NULL,
                [SortOrder] [int] NOT NULL,
             CONSTRAINT [PK_Status] PRIMARY KEY CLUSTERED ([Id] ASC)
            ) ON [PRIMARY]
            GO
            ALTER TABLE [dbo].[Status] ADD CONSTRAINT [DF_Status_SortOrder] DEFAULT ((0)) FOR [SortOrder]
            GO
            INSERT [dbo].[Status] ([Id], [Name], [SortOrder]) VALUES (1, N'Open', 1)
            GO
            INSERT [dbo].[Status] ([Id], [Name], [SortOrder]) VALUES (2, N'Closed', 2)
            GO
            INSERT [dbo].[Status] ([Id], [Name], [SortOrder]) VALUES (3, N'Archived', 3)
            GO";

        var result = _engine.Compare(oldSql, newSql);

        Assert.False(result.HasParseErrors);
        AssertValidTSql(result.MigrationScript);
        Assert.Contains("ALTER TABLE [dbo].[Status] ADD [SortOrder] INT NOT NULL CONSTRAINT [DF_Status_SortOrder] DEFAULT (0);", result.MigrationScript);
        Assert.Contains("ALTER TABLE [dbo].[Status] ALTER COLUMN [Name] NVARCHAR(100) NOT NULL;", result.MigrationScript);
        Assert.Contains("UPDATE [dbo].[Status] SET [SortOrder] = 1 WHERE [Id] = 1;", result.MigrationScript);
        Assert.Contains("INSERT INTO [dbo].[Status] ([Id], [Name], [SortOrder]) VALUES (3, N'Archived', 3);", result.MigrationScript);
    }

    [Fact]
    public void SemicolonInsideStringLiteral_InProcedure_IsDetectedAsChange()
    {
        const string oldSql = @"
            CREATE PROCEDURE [dbo].[sp_Msg] AS
            BEGIN
                SELECT N'a;b';
            END";

        const string newSql = @"
            CREATE PROCEDURE [dbo].[sp_Msg] AS
            BEGIN
                SELECT N'a b';
            END";

        var result = _engine.Compare(oldSql, newSql);

        Assert.True(result.HasChanges);
        AssertValidTSql(result.MigrationScript);
        Assert.Contains("N'a b'", result.MigrationScript);
    }

    [Fact]
    public void AlteringIdColumn_DoesNotDropUnrelatedIsValidCheckConstraint()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Orders] (
                [Id] INT NOT NULL,
                [IsValid] BIT NOT NULL,
                CONSTRAINT [CK_Orders_IsValid] CHECK ([IsValid] IN (0, 1))
            );";

        const string newSql = @"
            CREATE TABLE [dbo].[Orders] (
                [Id] BIGINT NOT NULL,
                [IsValid] BIT NOT NULL,
                CONSTRAINT [CK_Orders_IsValid] CHECK ([IsValid] IN (0, 1))
            );";

        var result = _engine.Compare(oldSql, newSql);

        AssertValidTSql(result.MigrationScript);
        Assert.Contains("ALTER TABLE [dbo].[Orders] ALTER COLUMN [Id] BIGINT NOT NULL;", result.MigrationScript);
        Assert.DoesNotContain("CK_Orders_IsValid", result.MigrationScript);
    }

    [Fact]
    public void UnnamedPrimaryKey_WhenPkColumnAltered_EmitsDynamicSysKeyConstraintsDrop()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Tags] (
                [Code] VARCHAR(10) NOT NULL PRIMARY KEY,
                [Label] NVARCHAR(50) NOT NULL
            );";

        const string newSql = @"
            CREATE TABLE [dbo].[Tags] (
                [Code] VARCHAR(30) NOT NULL PRIMARY KEY,
                [Label] NVARCHAR(50) NOT NULL
            );";

        var result = _engine.Compare(oldSql, newSql);

        AssertValidTSql(result.MigrationScript);
        Assert.Contains("FROM sys.key_constraints kc", result.MigrationScript);
        Assert.Contains("kc.type = N'PK'", result.MigrationScript);
    }

    [Fact]
    public void ModifiedUserDefinedType_InSafeMode_CommentsOutBothDropAndCreate()
    {
        const string oldSql = "CREATE TYPE [dbo].[PhoneNumber] FROM VARCHAR(15) NULL;";
        const string newSql = "CREATE TYPE [dbo].[PhoneNumber] FROM VARCHAR(25) NULL;";

        var safe = _engine.Compare(oldSql, newSql, new DiffOptions { CommentOutDestructiveChanges = true });

        AssertValidTSql(safe.MigrationScript);
        Assert.Contains("-- [SAFE MODE] DROP TYPE IF EXISTS [dbo].[PhoneNumber];", safe.MigrationScript);
        Assert.Contains("-- [SAFE MODE] Recreating modified type [dbo].[PhoneNumber] commented out", safe.MigrationScript);
        Assert.DoesNotContain("\nCREATE TYPE [dbo].[PhoneNumber]", safe.MigrationScript);
    }

    [Fact]
    public void LegacySqlServer2012Or2014Mode_EmitsValidSql2012SyntaxWithoutDropIfExistsOrCreateOrAlter()
    {
        const string oldSql = @"
            CREATE TYPE [dbo].[OldCode] FROM VARCHAR(10) NULL;
            CREATE SEQUENCE [dbo].[OldSeq] AS INT START WITH 1 INCREMENT BY 1;
            CREATE TABLE [dbo].[LegacyDrop] ([Id] INT NOT NULL PRIMARY KEY);
            CREATE TABLE [dbo].[Items] (
                [Id] INT NOT NULL,
                [Code] VARCHAR(10) NOT NULL,
                CONSTRAINT [PK_Items] PRIMARY KEY CLUSTERED ([Id]),
                CONSTRAINT [CK_Items_Code] CHECK (LEN([Code]) > 0)
            );
            CREATE NONCLUSTERED INDEX [IX_Items_Code] ON [dbo].[Items]([Code]);
            GO
            CREATE PROCEDURE [dbo].[sp_Old] AS BEGIN SELECT 1; END
            GO
            CREATE FUNCTION [dbo].[fn_Calc](@x INT) RETURNS INT AS BEGIN RETURN @x; END
            GO";

        const string newSql = @"
            CREATE TABLE [dbo].[Items] (
                [Id] INT NOT NULL,
                [Code] VARCHAR(20) NOT NULL,
                CONSTRAINT [PK_Items] PRIMARY KEY CLUSTERED ([Id])
            );
            GO
            CREATE PROCEDURE [dbo].[sp_New] AS BEGIN SELECT 2; END
            GO
            CREATE FUNCTION [dbo].[fn_Calc](@x INT) RETURNS INT AS BEGIN RETURN @x * 2; END
            GO";

        var result = _engine.Compare(oldSql, newSql, new DiffOptions
        {
            TargetVersion = SqlServerVersion.SqlServer2012Or2014,
            CommentOutDestructiveChanges = false,
            UseCreateOrAlter = true // Should automatically be overridden in legacy mode
        });

        Assert.False(result.HasParseErrors);
        Assert.DoesNotContain("DROP TABLE IF EXISTS", result.MigrationScript);
        Assert.DoesNotContain("DROP CONSTRAINT IF EXISTS", result.MigrationScript);
        Assert.DoesNotContain("DROP INDEX IF EXISTS", result.MigrationScript);
        Assert.DoesNotContain("DROP PROCEDURE IF EXISTS", result.MigrationScript);
        Assert.DoesNotContain("DROP FUNCTION IF EXISTS", result.MigrationScript);
        Assert.DoesNotContain("DROP SEQUENCE IF EXISTS", result.MigrationScript);
        Assert.DoesNotContain("DROP TYPE IF EXISTS", result.MigrationScript);
        Assert.DoesNotContain("CREATE OR ALTER", result.MigrationScript);

        Assert.Contains("IF OBJECT_ID(N'[dbo].[LegacyDrop]', N'U') IS NOT NULL", result.MigrationScript);
        Assert.Contains("IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Items_Code'", result.MigrationScript);
        Assert.Contains("IF EXISTS (SELECT 1 FROM sys.objects WHERE name = N'CK_Items_Code'", result.MigrationScript);
        Assert.Contains("IF OBJECT_ID(N'[dbo].[sp_Old]', N'P') IS NOT NULL", result.MigrationScript);
        Assert.Contains("IF OBJECT_ID(N'[dbo].[OldSeq]', N'SO') IS NOT NULL", result.MigrationScript);
        Assert.Contains("IF TYPE_ID(N'[dbo].[OldCode]') IS NOT NULL", result.MigrationScript);

        // Validate against Microsoft's official SQL Server 2012 (TSql110Parser) grammar!
        var sql2012Parser = new TSql110Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(result.MigrationScript);
        sql2012Parser.Parse(reader, out IList<ParseError> sql2012Errors);
        Assert.Empty(sql2012Errors);
    }
}
