using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace FivethTaskItransition.Service
{
    public class ApplicationContext : DbContext
    {
        public DbSet<User> Users => Set<User>();

        public ApplicationContext(DbContextOptions<ApplicationContext> options) : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresEnum<Status>("request_status");

            modelBuilder.Entity<User>(entity =>
            {
                entity.HasKey(u => u.id);
                entity.HasIndex(u => u.email).IsUnique();
                entity.HasIndex(u => u.verification_token);
            });

            modelBuilder.Entity<User>().HasData(
                new User
                {
                    id = 1,
                    name = "admin",
                    email = "kv000000@gmail.com",
                    password_hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("12345678"))),
                    status = Status.Active,
                    created_at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    last_active_at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                }
            );

            base.OnModelCreating(modelBuilder);
        }
    }
}