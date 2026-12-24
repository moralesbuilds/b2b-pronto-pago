using Microsoft.EntityFrameworkCore;
using Treasurer.Entities;

namespace Treasurer.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAttempt> PaymentAttempts => Set<PaymentAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Payment>(e =>
        {
            e.Property(p => p.Reference).HasMaxLength(100);
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            // Sin indice unico sobre Reference: un pago doble debe poder registrarse para detectarlo.
            e.HasIndex(p => p.Reference);
        });

        modelBuilder.Entity<PaymentAttempt>(e =>
        {
            e.Property(a => a.Reference).HasMaxLength(100);
            e.Property(a => a.Mode).HasConversion<string>().HasMaxLength(30);
            e.Property(a => a.Outcome).HasConversion<string>().HasMaxLength(30);
            e.HasIndex(a => a.Reference);
        });
    }
}
