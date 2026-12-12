using Npgsql;
using Microsoft.Extensions.Configuration;

namespace UluBilge.Data.Database
{
    public sealed class DatabaseConnectionSettings
    {
        public string ReadConnection { get; }
        public string WriteConnection { get; }

        public DatabaseConnectionSettings(IConfiguration configuration)
        {
            ReadConnection = GetValidatedConnectionString(configuration, nameof(ReadConnection));
            WriteConnection = GetValidatedConnectionString(configuration, nameof(WriteConnection));
        }

        private static string GetValidatedConnectionString(IConfiguration configuration, string name)
        {
            var connectionString = configuration.GetConnectionString(name);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException($"ConnectionStrings:{name} bağlantı bilgisi zorunludur.");
            }

            try
            {
                var builder = new NpgsqlConnectionStringBuilder(connectionString);
                if (string.IsNullOrWhiteSpace(builder.Host) || string.IsNullOrWhiteSpace(builder.Database))
                {
                    throw new InvalidOperationException($"ConnectionStrings:{name} bağlantı bilgisinde sunucu ve veritabanı belirtilmelidir.");
                }
                // Yerleşik fonksiyonların kullanıcı şemasındaki aynı adlı nesnelerle gölgelenmesini önler.
                builder.SearchPath = "pg_catalog";
                return builder.ConnectionString;
            }
            catch (ArgumentException)
            {
                // Bağlantı bilgisini ve ayrıştırma ayrıntılarını hata mesajına eklemeyin.
                throw new InvalidOperationException($"ConnectionStrings:{name} geçerli bir PostgreSQL bağlantı bilgisi değildir.");
            }

        }
    }
}
