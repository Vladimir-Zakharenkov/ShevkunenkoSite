BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261227133434_27-12-2026-16-33'
)
BEGIN
    ALTER TABLE [TextFile] ADD [ClearText] nvarchar(max) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261227133434_27-12-2026-16-33'
)
BEGIN
    ALTER TABLE [TextFile] ADD [HtmlText] nvarchar(max) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261227133434_27-12-2026-16-33'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261227133434_27-12-2026-16-33', N'11.0.0');
END;

COMMIT;
GO

