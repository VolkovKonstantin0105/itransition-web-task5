using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FivethTaskItransition.Service
{
    public class ApplicationContext : DbContext
    {
        public DbSet<User> Users => Set<User>();

        public ApplicationContext(DbContextOptions<ApplicationContext> options)
            : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var statusConverter = new ValueConverter<Status, string>(
                v => v.ToString().ToLowerInvariant(),
                v => Enum.Parse<Status>(v, true));

            var nullableStatusConverter = new ValueConverter<Status?, string?>(
                v => v == null ? null : v.Value.ToString().ToLowerInvariant(),
                v => v == null ? null : Enum.Parse<Status>(v, true));

            modelBuilder.Entity<User>(entity =>
            {
                entity.HasKey(u => u.id);
                entity.HasIndex(u => u.email).IsUnique();
                entity.HasIndex(u => u.verification_token);

                entity.Property(u => u.status)
                    .HasConversion(statusConverter)
                    .HasColumnType("text");

                entity.Property(u => u.status_before_block)
                    .HasConversion(nullableStatusConverter)
                    .HasColumnType("text");
            });

            modelBuilder.Entity<User>().HasData(
                new User
                {
                    id = 1,
                    name = "admin",
                    email = "kv000000@gmail.com",
                    password_hash = Convert.ToHexString(
                        SHA256.HashData(Encoding.UTF8.GetBytes("12345678"))),
                    status = Status.Active,
                    created_at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    last_active_at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                }
            );

            base.OnModelCreating(modelBuilder);
        }
    }
}
