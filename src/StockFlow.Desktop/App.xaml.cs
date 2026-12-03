using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using StockFlow.Domain;
using StockFlow.Infrastructure;

namespace StockFlow.Desktop;

public partial class App : System.Windows.Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var data = Environment.GetEnvironmentVariable("STOCKFLOW_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StockFlow");
        var logDirectory = Environment.GetEnvironmentVariable("STOCKFLOW_LOG_DIR") ?? Path.Combine(data, "Logs");
        Log.Logger = new LoggerConfiguration().WriteTo.File(Path.Combine(logDirectory, "stockflow-.log"),
            rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14).CreateLogger();
        try
        {
            var path = Path.Combine(data, "connection.bin");
            var sql = Environment.GetEnvironmentVariable("STOCKFLOW_SQL");
            var administrative = e.Args is ["--bootstrap"] or ["--seed-demo"];
            if (!administrative)
            {
                if (string.IsNullOrWhiteSpace(sql))
                    sql = await ReadSavedConnection(path);
                if (sql is not null)
                    await RuntimeSqlPolicy.VerifyAsync(sql);
                else
                {
                    sql = await ConfigureConnection(path);
                    if (sql is null)
                    {
                        Shutdown();
                        return;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(sql))
                throw new InvalidOperationException("Set STOCKFLOW_SQL for provisioning.");
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSerilog();
            builder.Services.AddDbContextFactory<StockFlowDb>(options => options.UseSqlServer(sql));
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<Session>();
            builder.Services.AddSingleton<SqlWork>();
            builder.Services.AddSingleton<IdentityService>();
            builder.Services.AddSingleton<CatalogService>();
            builder.Services.AddSingleton<StockEngine>();
            builder.Services.AddSingleton<TradeService>();
            builder.Services.AddSingleton<WarehouseService>();
            builder.Services.AddSingleton<Provisioning>();
            builder.Services.AddSingleton<Queries>();
            builder.Services.AddSingleton<Documents>();
            builder.Services.AddSingleton<BackupService>();
            builder.Services.AddSingleton<ShellViewModel>();
            builder.Services.AddSingleton<MainWindow>();
            _host = builder.Build();
            await _host.StartAsync();

            if (administrative)
            {
                var provision = _host.Services.GetRequiredService<Provisioning>();
                if (e.Args[0] == "--seed-demo")
                    await provision.SeedDemo(Environment.GetEnvironmentVariable("STOCKFLOW_DEMO_PASSWORD") ?? "");
                else
                    await provision.Bootstrap(Environment.GetEnvironmentVariable("STOCKFLOW_ADMIN_EMAIL") ?? "",
                        Environment.GetEnvironmentVariable("STOCKFLOW_ADMIN_PASSWORD") ?? "");
                Shutdown();
                return;
            }

            MainWindow = _host.Services.GetRequiredService<MainWindow>();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow.Show();
        }
        catch (Exception error)
        {
            Log.Error("Application startup failed with {ErrorType}", error.GetType().Name);
            if (e.Args is not (["--bootstrap"] or ["--seed-demo"]))
                new FormsWindow("StockFlow Desktop startup error", error is BusinessRuleException
                    ? error.Message : "StockFlow could not start. Check your SQL Server connection and application log.", [])
                    { WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true }.ShowDialog();
            Shutdown(1);
        }
    }

    private static async Task<string?> ReadSavedConnection(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var sql = Encoding.UTF8.GetString(ProtectedData.Unprotect(await File.ReadAllBytesAsync(path), null, DataProtectionScope.CurrentUser));
            RuntimeSqlPolicy.ValidateConnectionString(sql);
            return sql;
        }
        catch (Exception error) when (error is IOException or CryptographicException or UnauthorizedAccessException or ArgumentException or BusinessRuleException)
        {
            Log.Warning("Saved database configuration could not be loaded ({ErrorType})", error.GetType().Name);
            return null;
        }
    }

    private static async Task<string?> ConfigureConnection(string path)
    {
        const string title = "Database connection";
        while (true)
        {
            var setup = new FormsWindow(title, "Enter the SQL Server connection provided by your administrator.",
                [FormField.Secret("Connection string")]) { WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true };
            if (setup.ShowDialog() != true)
                return null;
            try
            {
                var sql = setup.Fields[0].Text;
                await SaveVerifiedConnection(path, sql);
                return sql;
            }
            catch (Exception error) when (error is SqlException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or BusinessRuleException)
            {
                Log.Warning("Database configuration failed ({ErrorType})", error.GetType().Name);
                new FormsWindow(title,
                    "Check the server, migrated database and encrypted connection for a restricted account. You can correct the connection and retry.", [])
                    { WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true }.ShowDialog();
            }
        }
    }

    internal static async Task SaveVerifiedConnection(string path, string sql)
    {
        await RuntimeSqlPolicy.VerifyAsync(sql);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, ProtectedData.Protect(Encoding.UTF8.GetBytes(sql), null, DataProtectionScope.CurrentUser));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
