using SqlDiff.Core;
using SqlDiff.Core.Models;
using SqlDiff.Core.Parsing;
using Xunit;

namespace SqlDiff.Core.Tests;

public class DataDiffTests
{
    private readonly SqlDiffEngine _engine = new();

    private static void AssertValidTSql(string sql)
    {
        var parser = new TSqlScriptParser();
        var model = parser.Parse(sql, "GeneratedMigration");
        Assert.Empty(model.ParseErrors);
    }

    [Fact]
    public void SeedDataWithPrimaryKeyAndIdentity_GeneratesInsertsUpdatesDeletesWithIdentityInsert()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Roles] (
                [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(50) NOT NULL,
                [Description] NVARCHAR(200) NULL
            );
            GO
            SET IDENTITY_INSERT [dbo].[Roles] ON;
            INSERT INTO [dbo].[Roles] ([Id], [Name], [Description]) VALUES (1, N'Admin', N'Full access');
            INSERT INTO [dbo].[Roles] ([Id], [Name], [Description]) VALUES (2, N'User', NULL);
            INSERT INTO [dbo].[Roles] ([Id], [Name], [Description]) VALUES (3, N'Deprecated', N'Old role');
            SET IDENTITY_INSERT [dbo].[Roles] OFF;";

        const string newSql = @"
            CREATE TABLE [dbo].[Roles] (
                [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(50) NOT NULL,
                [Description] NVARCHAR(200) NULL
            );
            GO
            SET IDENTITY_INSERT [dbo].[Roles] ON;
            INSERT INTO [dbo].[Roles] ([Id], [Name], [Description]) VALUES
                (1, N'Admin', N'Full access'),
                (2, N'StandardUser', N'Default user role'),
                (4, N'Auditor', N'Read-only access');
            SET IDENTITY_INSERT [dbo].[Roles] OFF;";

        var result = _engine.Compare(oldSql, newSql, new DiffOptions
        {
            IncludeDataDiff = true,
            CommentOutDestructiveChanges = true,
            IdempotentDataInserts = true
        });

        Assert.False(result.HasParseErrors);
        AssertValidTSql(result.MigrationScript);

        // Row 1 unchanged -> should not appear in UPDATE or INSERT
        Assert.DoesNotContain("WHERE [Id] = 1", result.MigrationScript);

        // Row 4 inserted with IDENTITY_INSERT and IF NOT EXISTS guard
        Assert.Contains("SET IDENTITY_INSERT [dbo].[Roles] ON;", result.MigrationScript);
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM [dbo].[Roles] WHERE [Id] = 4)", result.MigrationScript);
        Assert.Contains("INSERT INTO [dbo].[Roles] ([Id], [Name], [Description]) VALUES (4, N'Auditor', N'Read-only access');", result.MigrationScript);
        Assert.Contains("SET IDENTITY_INSERT [dbo].[Roles] OFF;", result.MigrationScript);

        // Row 2 updated with both changed columns
        Assert.Contains("UPDATE [dbo].[Roles] SET [Name] = N'StandardUser', [Description] = N'Default user role' WHERE [Id] = 2;", result.MigrationScript);

        // Row 3 deleted (commented out in Safe Mode)
        Assert.Contains("-- [SAFE MODE] DELETE FROM [dbo].[Roles] WHERE [Id] = 3;", result.MigrationScript);
        Assert.Equal(3, result.DataChangesCount);
    }

    [Fact]
    public void SeedDataWithForeignKeys_OrdersInsertsParentFirstAndDeletesChildFirst()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Countries] (
                [Id] INT NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(50) NOT NULL
            );
            CREATE TABLE [dbo].[Cities] (
                [Id] INT NOT NULL PRIMARY KEY,
                [CountryId] INT NOT NULL,
                [Name] NVARCHAR(50) NOT NULL,
                CONSTRAINT [FK_Cities_Countries] FOREIGN KEY ([CountryId]) REFERENCES [dbo].[Countries]([Id])
            );
            INSERT INTO [dbo].[Countries] ([Id], [Name]) VALUES (1, N'Egypt'), (2, N'OldCountry');
            INSERT INTO [dbo].[Cities] ([Id], [CountryId], [Name]) VALUES (10, 1, N'Cairo'), (20, 2, N'OldCity');";

        const string newSql = @"
            CREATE TABLE [dbo].[Countries] (
                [Id] INT NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(50) NOT NULL
            );
            CREATE TABLE [dbo].[Cities] (
                [Id] INT NOT NULL PRIMARY KEY,
                [CountryId] INT NOT NULL,
                [Name] NVARCHAR(50) NOT NULL,
                CONSTRAINT [FK_Cities_Countries] FOREIGN KEY ([CountryId]) REFERENCES [dbo].[Countries]([Id])
            );
            INSERT INTO [dbo].[Countries] ([Id], [Name]) VALUES (1, N'Egypt'), (3, N'UAE');
            INSERT INTO [dbo].[Cities] ([Id], [CountryId], [Name]) VALUES (10, 1, N'Cairo'), (30, 3, N'Dubai');";

        var result = _engine.Compare(oldSql, newSql, new DiffOptions
        {
            IncludeDataDiff = true,
            CommentOutDestructiveChanges = false
        });

        AssertValidTSql(result.MigrationScript);

        var script = result.MigrationScript;
        int deleteCity = script.IndexOf("DELETE FROM [dbo].[Cities] WHERE [Id] = 20;");
        int deleteCountry = script.IndexOf("DELETE FROM [dbo].[Countries] WHERE [Id] = 2;");
        int insertCountry = script.IndexOf("INSERT INTO [dbo].[Countries] ([Id], [Name]) VALUES (3, N'UAE');");
        int insertCity = script.IndexOf("INSERT INTO [dbo].[Cities] ([Id], [CountryId], [Name]) VALUES (30, 3, N'Dubai');");

        Assert.True(deleteCity > 0 && deleteCountry > 0 && insertCountry > 0 && insertCity > 0);
        // Child deleted BEFORE parent
        Assert.True(deleteCity < deleteCountry);
        // Parent inserted BEFORE child
        Assert.True(insertCountry < insertCity);
    }

    [Fact]
    public void SeedDataWithoutPrimaryKey_MatchesByFullRowAndHandlesNullsInWhereClause()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[FeatureFlags] (
                [Key] NVARCHAR(50) NOT NULL,
                [Notes] NVARCHAR(100) NULL
            );
            INSERT INTO [dbo].[FeatureFlags] ([Key], [Notes]) VALUES (N'DarkMode', NULL);
            INSERT INTO [dbo].[FeatureFlags] ([Key], [Notes]) VALUES (N'OldFlag', NULL);";

        const string newSql = @"
            CREATE TABLE [dbo].[FeatureFlags] (
                [Key] NVARCHAR(50) NOT NULL,
                [Notes] NVARCHAR(100) NULL
            );
            INSERT INTO [dbo].[FeatureFlags] ([Key], [Notes]) VALUES (N'DarkMode', NULL);
            INSERT INTO [dbo].[FeatureFlags] ([Key], [Notes]) VALUES (N'NewFlag', N'Beta');";

        var result = _engine.Compare(oldSql, newSql, new DiffOptions
        {
            IncludeDataDiff = true,
            CommentOutDestructiveChanges = false
        });

        AssertValidTSql(result.MigrationScript);
        Assert.Contains("DELETE TOP (1) FROM [dbo].[FeatureFlags] WHERE [Key] = N'OldFlag' AND [Notes] IS NULL;", result.MigrationScript);
        Assert.Contains("INSERT INTO [dbo].[FeatureFlags] ([Key], [Notes]) VALUES (N'NewFlag', N'Beta');", result.MigrationScript);
        Assert.DoesNotContain("DarkMode", result.MigrationScript);
    }

    [Fact]
    public void IncludeDataDiffFalse_SkipsAllDataChanges()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Lookup] ([Id] INT NOT NULL PRIMARY KEY, [Val] NVARCHAR(50));
            INSERT INTO [dbo].[Lookup] ([Id], [Val]) VALUES (1, N'A');";

        const string newSql = @"
            CREATE TABLE [dbo].[Lookup] ([Id] INT NOT NULL PRIMARY KEY, [Val] NVARCHAR(50));
            INSERT INTO [dbo].[Lookup] ([Id], [Val]) VALUES (1, N'B'), (2, N'C');";

        var result = _engine.Compare(oldSql, newSql, new DiffOptions { IncludeDataDiff = false });

        Assert.False(result.HasChanges);
        Assert.Equal(0, result.DataChangesCount);
    }

    [Fact]
    public void PositionalInsertWithoutColumnList_OnIdentityTable_ParsesAndDiffsRows()
    {
        const string oldSql = @"
            CREATE TABLE [dbo].[Categories] (
                [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(50) NOT NULL
            );
            INSERT INTO [dbo].[Categories] VALUES (N'Books');";

        const string newSql = @"
            CREATE TABLE [dbo].[Categories] (
                [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                [Name] NVARCHAR(50) NOT NULL
            );
            INSERT INTO [dbo].[Categories] VALUES (N'Books');
            INSERT INTO [dbo].[Categories] VALUES (N'Electronics');";

        var result = _engine.Compare(oldSql, newSql);

        AssertValidTSql(result.MigrationScript);
        Assert.Equal(1, result.DataChangesCount);
        Assert.Contains("INSERT INTO [dbo].[Categories] ([Name]) VALUES (N'Electronics');", result.MigrationScript);
        Assert.DoesNotContain("SET IDENTITY_INSERT", result.MigrationScript);
    }
}
