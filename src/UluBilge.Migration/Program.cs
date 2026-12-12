using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System.Diagnostics;

namespace UluBilge.Migration
{
    internal static class Program
    {
        private static async Task<int> Main()
        {
            try
            {
                return await RunAsync();
            }
            catch (Exception exception)
            {
                WriteLine($"Veritabanı geçişi başarısız: {exception.Message}", ConsoleColor.Red);
                return 1;
            }
        }

        private static async Task<int> RunAsync()
        {
            var baseDirectory = AppContext.BaseDirectory;
            var configuration = new ConfigurationBuilder()
                .SetBasePath(baseDirectory)
                .AddJsonFile("appsettings.json", optional: false)
                .AddEnvironmentVariables()
                .Build();

            var connectionString = configuration.GetConnectionString("WriteConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("ConnectionStrings:WriteConnection bulunamadı.");

            var connectionInfo = new NpgsqlConnectionStringBuilder(connectionString);
            WriteLine($"Proje: {configuration["ProjectName"] ?? "Migration"}", ConsoleColor.Cyan);
            WriteLine($"PostgreSQL: {connectionInfo.Host}:{connectionInfo.Port} / {connectionInfo.Database}", ConsoleColor.Cyan);

            var migrationsDirectory = Path.Combine(baseDirectory, "Migrations");
            if (!Directory.Exists(migrationsDirectory))
                throw new DirectoryNotFoundException($"Veritabanı geçiş klasörü bulunamadı: {migrationsDirectory}");

            var files = Directory.GetFiles(migrationsDirectory, "*.sql")
                .OrderBy(Path.GetFileName, StringComparer.Ordinal)
                .ToArray();

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();

            // Aynı veritabanında eşzamanlı iki migration işlemi çalışmasın. Bağlantı kapanınca kilit bırakılır.
            await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_lock(8462911052001);", connection))
            {
                lockCommand.CommandTimeout = 120;
                await lockCommand.ExecuteNonQueryAsync();
            }

            try
            {
                await EnsureHistoryTableAsync(connection);
                var appliedMigrations = await GetAppliedMigrationsAsync(connection);
                var productVersion = typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
                var totalStopwatch = Stopwatch.StartNew();
                var appliedCount = 0;
                var skippedCount = 0;

                foreach (var file in files)
                {
                    var migrationId = Path.GetFileNameWithoutExtension(file);
                    if (appliedMigrations.Contains(migrationId))
                    {
                        WriteLine($"[ATLANDI] {migrationId} (zaten uygulanmış)", ConsoleColor.Yellow);
                        skippedCount++;
                        continue;
                    }

                    var sql = await File.ReadAllTextAsync(file);
                    if (string.IsNullOrWhiteSpace(sql))
                        throw new InvalidOperationException($"Boş migration dosyası: {migrationId}");

                    var stopwatch = Stopwatch.StartNew();
                    await using var transaction = await connection.BeginTransactionAsync();
                    try
                    {
                        // SQL metni tek parça gönderilir; PostgreSQL dollar-quoted fonksiyonları bölünmez.
                        await using (var command = new NpgsqlCommand(sql, connection, transaction))
                        {
                            command.CommandTimeout = 120;
                            await command.ExecuteNonQueryAsync();
                        }

                        await using (var historyCommand = new NpgsqlCommand("""
                            INSERT INTO public.__migrationshistory (migrationid, productversion, createdate)
                            VALUES (@migrationId, @productVersion, @createDate);
                            """, connection, transaction))
                        {
                            historyCommand.Parameters.AddWithValue("migrationId", migrationId);
                            historyCommand.Parameters.AddWithValue("productVersion", productVersion);
                            historyCommand.Parameters.AddWithValue("createDate", NpgsqlDbType.TimestampTz, DateTime.UtcNow);
                            await historyCommand.ExecuteNonQueryAsync();
                        }

                        await transaction.CommitAsync();
                        WriteLine($"[BAŞARILI] {migrationId} ({stopwatch.ElapsedMilliseconds} ms)", ConsoleColor.Green);
                        appliedCount++;
                    }
                    catch (Exception exception)
                    {
                        await transaction.RollbackAsync();
                        throw new InvalidOperationException($"{migrationId} geri alındı. {exception.Message}", exception);
                    }
                }

                WriteLine($"Tamamlandı: {appliedCount} uygulandı, {skippedCount} atlandı ({totalStopwatch.ElapsedMilliseconds} ms).", ConsoleColor.Green);
                return 0;
            }
            finally
            {
                if (connection.State == System.Data.ConnectionState.Open)
                {
                    await using var unlockCommand = new NpgsqlCommand("SELECT pg_advisory_unlock(8462911052001);", connection);
                    await unlockCommand.ExecuteNonQueryAsync();
                }
            }
        }

        private static async Task EnsureHistoryTableAsync(NpgsqlConnection connection)
        {
            await using var command = new NpgsqlCommand("""
                CREATE TABLE IF NOT EXISTS public.__migrationshistory (
                    migrationid varchar(150) PRIMARY KEY,
                    productversion varchar(32) NOT NULL,
                    createdate timestamp(3) with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                """, connection);
            await command.ExecuteNonQueryAsync();
        }

        private static async Task<HashSet<string>> GetAppliedMigrationsAsync(NpgsqlConnection connection)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            await using var command = new NpgsqlCommand("SELECT migrationid FROM public.__migrationshistory;", connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                result.Add(reader.GetString(0));

            return result;
        }

        private static void WriteLine(string text, ConsoleColor color)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ResetColor();
        }
    }
}
