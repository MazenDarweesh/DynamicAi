IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251028121311_InitialCreate'
)
BEGIN
    CREATE TABLE [QueryLogs] (
        [Id] uniqueidentifier NOT NULL,
        [RawQuestion] nvarchar(max) NOT NULL,
        [GeneratedSql] nvarchar(max) NULL,
        [WasSuccessful] bit NOT NULL,
        [ErrorMessage] nvarchar(max) NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_QueryLogs] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251028121311_InitialCreate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20251028121311_InitialCreate', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251228151139_AddTrainingExamples'
)
BEGIN
    CREATE TABLE [TrainingExamples] (
        [Id] uniqueidentifier NOT NULL,
        [NaturalQuery] nvarchar(max) NOT NULL,
        [GeneratedSql] nvarchar(max) NOT NULL,
        [SchemaContext] nvarchar(max) NULL,
        [FeedbackSource] nvarchar(max) NOT NULL,
        [IsVerified] bit NOT NULL,
        [CorrectionNotes] nvarchar(max) NULL,
        [TenantId] int NULL,
        [OriginalQueryLogId] uniqueidentifier NULL,
        [CreatedAt] datetime2 NOT NULL,
        [VerifiedAt] datetime2 NULL,
        CONSTRAINT [PK_TrainingExamples] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251228151139_AddTrainingExamples'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20251228151139_AddTrainingExamples', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251229142753_AddSchemaContextToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [CompanyId] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251229142753_AddSchemaContextToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [SchemaContext] nvarchar(max) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251229142753_AddSchemaContextToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [TenantId] nvarchar(max) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251229142753_AddSchemaContextToQueryLog'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20251229142753_AddSchemaContextToQueryLog', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251229145423_AddErrorMessageToTrainingExample'
)
BEGIN
    ALTER TABLE [TrainingExamples] ADD [ErrorMessage] nvarchar(max) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20251229145423_AddErrorMessageToTrainingExample'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20251229145423_AddErrorMessageToTrainingExample', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [ConfidenceScore] real NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [FeedbackStatus] nvarchar(max) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [GeminiCost] decimal(18,2) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [HandlerType] nvarchar(max) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [InputTokens] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [IsAmbiguous] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [LatencyMs] int NOT NULL DEFAULT 0;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [OutputTokens] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [WasFallback] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260113143000_AddObservabilityFieldsToQueryLog'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20260113143000_AddObservabilityFieldsToQueryLog', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260115142606_UpdateGeminiCostPrecision'
)
BEGIN
    DECLARE @var sysname;
    SELECT @var = [d].[name]
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[QueryLogs]') AND [c].[name] = N'GeminiCost');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [QueryLogs] DROP CONSTRAINT [' + @var + '];');
    ALTER TABLE [QueryLogs] ALTER COLUMN [GeminiCost] decimal(18,8) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260115142606_UpdateGeminiCostPrecision'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20260115142606_UpdateGeminiCostPrecision', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260126120738_AddConversationTurns'
)
BEGIN
    CREATE TABLE [ConversationTurns] (
        [Id] uniqueidentifier NOT NULL,
        [SessionId] nvarchar(100) NOT NULL,
        [Question] nvarchar(max) NOT NULL,
        [Intent] nvarchar(50) NOT NULL,
        [SqlExecuted] nvarchar(max) NULL,
        [ResultSampleJson] nvarchar(max) NULL,
        [IsRelevantForContext] bit NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_ConversationTurns] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260126120738_AddConversationTurns'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20260126120738_AddConversationTurns', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260211124134_AddLlmUsageLog'
)
BEGIN
    DROP TABLE [ConversationTurns];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260211124134_AddLlmUsageLog'
)
BEGIN
    CREATE TABLE [LlmUsageLogs] (
        [Id] uniqueidentifier NOT NULL,
        [RequestId] nvarchar(max) NOT NULL,
        [OperationType] nvarchar(50) NOT NULL,
        [ProviderName] nvarchar(max) NOT NULL,
        [ModelName] nvarchar(max) NOT NULL,
        [InputTokens] int NOT NULL,
        [OutputTokens] int NOT NULL,
        [CachedTokens] int NOT NULL,
        [CostUsd] decimal(18,8) NOT NULL,
        [TenantId] nvarchar(max) NULL,
        [CompanyId] int NULL,
        [CreatedAt] datetime2 NOT NULL,
        CONSTRAINT [PK_LlmUsageLogs] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260211124134_AddLlmUsageLog'
)
BEGIN
    CREATE INDEX [IX_LlmUsageLogs_CreatedAt] ON [LlmUsageLogs] ([CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260211124134_AddLlmUsageLog'
)
BEGIN
    CREATE INDEX [IX_LlmUsageLogs_CreatedAt_OperationType] ON [LlmUsageLogs] ([CreatedAt], [OperationType]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260211124134_AddLlmUsageLog'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20260211124134_AddLlmUsageLog', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614085238_AddPageIdToQueryLogAndTrainingExample'
)
BEGIN
    ALTER TABLE [TrainingExamples] ADD [PageId] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614085238_AddPageIdToQueryLogAndTrainingExample'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [PageId] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614085238_AddPageIdToQueryLogAndTrainingExample'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20260614085238_AddPageIdToQueryLogAndTrainingExample', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614094019_AddColumnSynonyms'
)
BEGIN
    CREATE TABLE [ColumnSynonyms] (
        [Id] uniqueidentifier NOT NULL,
        [PageId] int NOT NULL,
        [TableName] nvarchar(450) NOT NULL,
        [ColumnName] nvarchar(450) NOT NULL,
        [UserTerm] nvarchar(450) NOT NULL,
        [Language] nvarchar(max) NOT NULL,
        [IsApproved] bit NOT NULL,
        [OccurrenceCount] int NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [ApprovedAt] datetime2 NULL,
        [ApprovedBy] nvarchar(max) NULL,
        CONSTRAINT [PK_ColumnSynonyms] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614094019_AddColumnSynonyms'
)
BEGIN
    CREATE INDEX [IX_ColumnSynonyms_PageId_IsApproved] ON [ColumnSynonyms] ([PageId], [IsApproved]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614094019_AddColumnSynonyms'
)
BEGIN
    CREATE UNIQUE INDEX [IX_ColumnSynonyms_PageId_TableName_ColumnName_UserTerm] ON [ColumnSynonyms] ([PageId], [TableName], [ColumnName], [UserTerm]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614094019_AddColumnSynonyms'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20260614094019_AddColumnSynonyms', N'9.0.10');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614101209_AddSelfHealingUsed'
)
BEGIN
    ALTER TABLE [QueryLogs] ADD [SelfHealingUsed] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20260614101209_AddSelfHealingUsed'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20260614101209_AddSelfHealingUsed', N'9.0.10');
END;

COMMIT;
GO

