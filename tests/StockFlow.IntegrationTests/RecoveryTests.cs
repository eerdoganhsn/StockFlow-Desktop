using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Domain;
using StockFlow.Infrastructure;
using Testcontainers.MsSql;
using Xunit;

namespace StockFlow.IntegrationTests;

public sealed class RecoveryTests
{
    [SqlFact]
    public async Task Verified_backup_restores_into_a_new_disposable_database()
    {
        await using var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithPassword($"Tmp!{Guid.NewGuid():N}").Build();
        await container.StartAsync();
        var target = new SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = "StockFlowRecovery" };
        using var provider = new ServiceCollection().AddDbContextFactory<StockFlowDb>(o => o.UseSqlServer(target.ConnectionString))
            .BuildServiceProvider();
        var contexts = provider.GetRequiredService<IDbContextFactory<StockFlowDb>>();
        var session = new Session(TimeProvider.System);
        var work = new SqlWork(contexts, session, TimeProvider.System);
        var identity = new IdentityService(work, session);
        var provision = new Provisioning(contexts, work);
        var password = $"Test-{Guid.NewGuid():N}";
        await provision.Migrate();
        var user = await provision.Bootstrap("restorer@example.test", password);
        var runtimePassword = $"Runtime!{Guid.NewGuid():N}";
        var operatorPassword = $"Operator!{Guid.NewGuid():N}";
        await using (var administrator = new SqlConnection(target.ConnectionString))
        {
            await administrator.OpenAsync();
            await using var grants = administrator.CreateCommand();
            grants.CommandText = $"""
                CREATE LOGIN [audit_runtime] WITH PASSWORD = '{runtimePassword}';
                CREATE USER [audit_runtime] FOR LOGIN [audit_runtime];
                GRANT SELECT, UPDATE ON dbo.Users TO [audit_runtime];
                GRANT SELECT ON dbo.Settings TO [audit_runtime];
                GRANT SELECT, INSERT ON dbo.AuditLog TO [audit_runtime];
                GRANT SELECT, INSERT, UPDATE ON dbo.Notifications TO [audit_runtime];
                GRANT SELECT, DELETE ON dbo.NotificationReads TO [audit_runtime];

                CREATE LOGIN [audit_backup] WITH PASSWORD = '{operatorPassword}';
                CREATE USER [audit_backup] FOR LOGIN [audit_backup];
                ALTER ROLE db_backupoperator ADD MEMBER [audit_backup];
                ALTER SERVER ROLE dbcreator ADD MEMBER [audit_backup];
                """;
            await grants.ExecuteNonQueryAsync();
        }

        var runtime = new SqlConnectionStringBuilder(target.ConnectionString) { UserID = "audit_runtime", Password = runtimePassword };
        var backupLogin = new SqlConnectionStringBuilder(target.ConnectionString)
        { UserID = "audit_backup", Password = operatorPassword, Encrypt = SqlConnectionEncryptOption.Mandatory };
        await RuntimeSqlPolicy.VerifyAsync(runtime.ConnectionString);
        await Assert.ThrowsAsync<BusinessRuleException>(() => RuntimeSqlPolicy.VerifyAsync(backupLogin.ConnectionString));
        using var runtimeProvider = new ServiceCollection().AddDbContextFactory<StockFlowDb>(o => o.UseSqlServer(runtime.ConnectionString))
            .BuildServiceProvider();
        var runtimeContexts = runtimeProvider.GetRequiredService<IDbContextFactory<StockFlowDb>>();
        work = new SqlWork(runtimeContexts, session, TimeProvider.System);
        identity = new IdentityService(work, session);
        await identity.Login("restorer@example.test", password);

        const string backupFolder = "/var/opt/mssql/data";
        var old = Environment.GetEnvironmentVariable("STOCKFLOW_SERVER_BACKUP_DIR");
        var oldLogin = Environment.GetEnvironmentVariable("STOCKFLOW_BACKUP_SQL");
        Environment.SetEnvironmentVariable("STOCKFLOW_SERVER_BACKUP_DIR", backupFolder);
        string backup;
        try
        {
            var backupService = new BackupService(work);
            var queries = new Queries(work);
            Environment.SetEnvironmentVariable("STOCKFLOW_BACKUP_SQL", null);
            await Assert.ThrowsAsync<BusinessRuleException>(() => backupService.Backup());
            await Assert.ThrowsAsync<BusinessRuleException>(() => backupService.Backup());
            Assert.Single((await queries.Notifications(0)).Items, x => x.Kind == "Backup");

            Environment.SetEnvironmentVariable("STOCKFLOW_BACKUP_SQL", backupLogin.ConnectionString);
            backup = await backupService.Backup();
            Assert.Equal(backup, await backupService.Verify(backup));
            Assert.Equal(4, (await queries.Backups(0)).Items.Count);
            Assert.Empty((await queries.Notifications(0)).Items);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STOCKFLOW_SERVER_BACKUP_DIR", old);
            Environment.SetEnvironmentVariable("STOCKFLOW_BACKUP_SQL", oldLogin);
        }

        await using var master = new SqlConnection(container.GetConnectionString());
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandTimeout = 60;
        command.Parameters.AddWithValue("@backup", $"{backupFolder}/{backup}");
        command.CommandText = "RESTORE FILELISTONLY FROM DISK = @backup";
        var files = new Dictionary<string, string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                files.Add(reader.GetString(reader.GetOrdinal("Type")), reader.GetString(reader.GetOrdinal("LogicalName")));
        command.Parameters.AddWithValue("@data", files["D"]);
        command.Parameters.AddWithValue("@log", files["L"]);
        command.CommandText = """
            RESTORE DATABASE [StockFlowRecoveryCopy] FROM DISK = @backup WITH CHECKSUM,
              MOVE @data TO '/var/opt/mssql/data/StockFlowRecoveryCopy.mdf',
              MOVE @log TO '/var/opt/mssql/data/StockFlowRecoveryCopy_log.ldf';
            """;
        await command.ExecuteNonQueryAsync();
        target.InitialCatalog = "StockFlowRecoveryCopy";
        await using var restored = new StockFlowDb(new DbContextOptionsBuilder<StockFlowDb>().UseSqlServer(target.ConnectionString).Options);
        Assert.True(await restored.Users.AnyAsync(x => x.Id == user));
        Assert.Empty(await restored.Database.GetPendingMigrationsAsync());
    }
}
