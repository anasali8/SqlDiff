namespace SqlDiff.Desktop;

internal static class SampleScripts
{
    public const string OldSql = @"-- Old Database Script (v1.0)
CREATE TABLE [dbo].[Roles] (
    [Id] INT IDENTITY(1,1) NOT NULL,
    [Name] NVARCHAR(50) NOT NULL,
    CONSTRAINT [PK_Roles] PRIMARY KEY CLUSTERED ([Id] ASC)
);
GO

CREATE TABLE [dbo].[Users] (
    [Id] INT IDENTITY(1,1) NOT NULL,
    [Username] NVARCHAR(50) NOT NULL,
    [Email] NVARCHAR(100) NULL,
    [RoleId] INT NOT NULL,
    [LegacyFlag] BIT NULL,
    CONSTRAINT [PK_Users] PRIMARY KEY CLUSTERED ([Id] ASC),
    CONSTRAINT [FK_Users_Roles] FOREIGN KEY ([RoleId]) REFERENCES [dbo].[Roles]([Id])
);
GO

CREATE TABLE [dbo].[TempAudit] (
    [Id] INT NOT NULL PRIMARY KEY
);
GO

CREATE PROCEDURE [dbo].[sp_GetUsers]
AS
BEGIN
    SELECT [Id], [Username], [Email] FROM [dbo].[Users];
END
GO

-- Seed Data (v1.0)
SET IDENTITY_INSERT [dbo].[Roles] ON;
INSERT INTO [dbo].[Roles] ([Id], [Name]) VALUES (1, N'Admin');
INSERT INTO [dbo].[Roles] ([Id], [Name]) VALUES (2, N'Member');
INSERT INTO [dbo].[Roles] ([Id], [Name]) VALUES (3, N'Guest');
SET IDENTITY_INSERT [dbo].[Roles] OFF;
GO";

    public const string NewSql = @"-- New Database Script (v2.0)
CREATE TABLE [dbo].[Roles] (
    [Id] INT IDENTITY(1,1) NOT NULL,
    [Name] NVARCHAR(80) NOT NULL,
    [IsSystem] BIT NOT NULL CONSTRAINT [DF_Roles_IsSystem] DEFAULT (0),
    CONSTRAINT [PK_Roles] PRIMARY KEY CLUSTERED ([Id] ASC)
);
GO

CREATE TABLE [dbo].[Users] (
    [Id] INT IDENTITY(1,1) NOT NULL,
    [Username] NVARCHAR(100) NOT NULL,
    [Email] NVARCHAR(200) NOT NULL,
    [RoleId] INT NOT NULL,
    [CreatedAt] DATETIME2(7) NOT NULL CONSTRAINT [DF_Users_CreatedAt] DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT [PK_Users] PRIMARY KEY CLUSTERED ([Id] ASC),
    CONSTRAINT [UQ_Users_Username] UNIQUE NONCLUSTERED ([Username] ASC),
    CONSTRAINT [FK_Users_Roles] FOREIGN KEY ([RoleId]) REFERENCES [dbo].[Roles]([Id])
);
GO

CREATE NONCLUSTERED INDEX [IX_Users_RoleId] ON [dbo].[Users] ([RoleId] ASC) INCLUDE ([Username]);
GO

CREATE TABLE [sales].[Orders] (
    [OrderId] INT IDENTITY(1,1) NOT NULL,
    [UserId] INT NOT NULL,
    [TotalAmount] DECIMAL(18, 2) NOT NULL CONSTRAINT [DF_Orders_TotalAmount] DEFAULT (0),
    CONSTRAINT [PK_Orders] PRIMARY KEY CLUSTERED ([OrderId] ASC),
    CONSTRAINT [FK_Orders_Users] FOREIGN KEY ([UserId]) REFERENCES [dbo].[Users]([Id])
);
GO

CREATE OR ALTER PROCEDURE [dbo].[sp_GetUsers]
AS
BEGIN
    SELECT u.[Id], u.[Username], u.[Email], r.[Name] AS RoleName
    FROM [dbo].[Users] u
    INNER JOIN [dbo].[Roles] r ON r.[Id] = u.[RoleId];
END
GO

CREATE OR ALTER VIEW [dbo].[vw_ActiveUserOrders]
AS
    SELECT u.[Username], o.[OrderId], o.[TotalAmount]
    FROM [dbo].[Users] u
    INNER JOIN [sales].[Orders] o ON o.[UserId] = u.[Id];
GO

-- Seed Data (v2.0)
SET IDENTITY_INSERT [dbo].[Roles] ON;
INSERT INTO [dbo].[Roles] ([Id], [Name], [IsSystem]) VALUES (1, N'Administrator', 1);
INSERT INTO [dbo].[Roles] ([Id], [Name], [IsSystem]) VALUES (2, N'Member', 0);
INSERT INTO [dbo].[Roles] ([Id], [Name], [IsSystem]) VALUES (4, N'Auditor', 1);
SET IDENTITY_INSERT [dbo].[Roles] OFF;
GO";
}
