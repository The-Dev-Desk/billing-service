SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF DATABASE_PRINCIPAL_ID(N'BillingPayerRuntime') IS NOT NULL
        THROW 51000, 'BillingPayerRuntime already exists; inspect it before changing permissions.', 1;
    IF OBJECT_ID(N'dbo.BillingAccounts', N'U') IS NULL OR OBJECT_ID(N'dbo.BillingOrganizations', N'U') IS NULL
        THROW 51001, 'The Billing payer tables do not exist; verify the migration baseline.', 1;

    CREATE ROLE BillingPayerRuntime AUTHORIZATION dbo;
    GRANT SELECT, INSERT ON OBJECT::dbo.BillingAccounts TO BillingPayerRuntime;
    GRANT SELECT, INSERT ON OBJECT::dbo.BillingOrganizations TO BillingPayerRuntime;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
