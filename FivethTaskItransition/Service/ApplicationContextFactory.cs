using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FivethTaskItransition.Service
{
    public class ApplicationContextFactory
        : IDesignTimeDbContextFactory<ApplicationContext>
    {
        public ApplicationContext CreateDbContext(string[] args)
        {
            string? rawConnection =
                Environment.GetEnvironmentVariable("DATABASE_URL");

            if (string.IsNullOrWhiteSpace(rawConnection))
            {
                throw new InvalidOperationException(
                    "DATABASE_URL не установлена.");
            }

            string connection;

            if (rawConnection.StartsWith("postgresql://",
                    StringComparison.OrdinalIgnoreCase) ||
                rawConnection.StartsWith("postgres://",
                    StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(rawConnection);

                var userInfo = uri.UserInfo.Split(':', 2);

                string username =
                    Uri.UnescapeDataString(userInfo[0]);

                string password = userInfo.Length > 1
                    ? Uri.UnescapeDataString(userInfo[1])
                    : "";

                var builder = new Npgsql.NpgsqlConnectionStringBuilder
                {
                    Host = uri.Host,
                    Port = uri.Port > 0 ? uri.Port : 5432,
                    Database = uri.AbsolutePath.Trim('/'),
                    Username = username,
                    Password = password,
                    SslMode = Npgsql.SslMode.Require,
                    TrustServerCertificate = true
                };

                connection = builder.ConnectionString;
            }
            else
            {
                connection = rawConnection;
            }

            var options =
                new DbContextOptionsBuilder<ApplicationContext>()
                    .UseNpgsql(connection)
                    .Options;

            return new ApplicationContext(options);
        }
    }
}
