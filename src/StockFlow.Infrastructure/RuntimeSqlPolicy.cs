using Microsoft.Data.SqlClient;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public static class RuntimeSqlPolicy
{
    public static void ValidateConnectionString(string connectionString)
    {
        var parsed = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(parsed.DataSource) || string.IsNullOrWhiteSpace(parsed.InitialCatalog) ||
            string.Equals(parsed.UserID, "sa", StringComparison.OrdinalIgnoreCase) ||
            parsed.Encrypt == SqlConnectionEncryptOption.Optional || parsed.PersistSecurityInfo)
            throw new BusinessRuleException("Specify an encrypted connection to the StockFlow database using a restricted login.");
    }

    public static async Task VerifyAsync(string connectionString, CancellationToken ct = default)
    {
        ValidateConnectionString(connectionString);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CASE WHEN USER_NAME() = 'dbo'
                OR IS_SRVROLEMEMBER('sysadmin') = 1
                OR HAS_PERMS_BY_NAME(NULL, NULL, 'CONTROL SERVER') = 1
                OR HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY LOGIN') = 1
                OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CONTROL') = 1
                OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER ANY USER') = 1
                OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER ANY ROLE') = 1
                OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'BACKUP DATABASE') = 1
                OR IS_ROLEMEMBER('db_ddladmin') = 1
                OR IS_ROLEMEMBER('db_datareader') = 1
                OR IS_ROLEMEMBER('db_datawriter') = 1
                OR EXISTS (
                    SELECT 1 FROM (VALUES ('dbo.AuditLog'), ('dbo.Operations'), ('dbo.StockMovements'),
                        ('dbo.Postings'), ('dbo.PostingLines'), ('dbo.Ledger'), ('dbo.AccountDocuments')) AS history(Name)
                    WHERE HAS_PERMS_BY_NAME(history.Name, 'OBJECT', 'UPDATE') = 1
                        OR HAS_PERMS_BY_NAME(history.Name, 'OBJECT', 'DELETE') = 1
                ) THEN 1 ELSE 0 END;
            """;
        if ((int)(await command.ExecuteScalarAsync(ct))! != 0)
            throw new BusinessRuleException("The SQL account has elevated permissions. Use the restricted StockFlow runtime account.");

        command.CommandText = "SELECT TOP (0) 1 FROM dbo.Users;";
        await command.ExecuteNonQueryAsync(ct);
    }
}
