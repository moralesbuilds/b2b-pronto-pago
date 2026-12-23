using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.ToTable("Users", t =>
                t.HasCheckConstraint("CK_Users_Role", "\"Role\" IN ('SUPPLIER', 'OPERATOR')"));

            user.HasKey(u => u.Id);
            user.Property(u => u.Id).HasColumnType("bigint").UseIdentityByDefaultColumn();
            user.Property(u => u.Provider).HasMaxLength(5);
            user.Property(u => u.Name).HasMaxLength(255).IsRequired();
            user.Property(u => u.Username).HasMaxLength(255).IsRequired();
            user.Property(u => u.Role).HasConversion<string>().HasColumnType("text").IsRequired();

            user.HasIndex(u => u.Provider).IsUnique();
            user.HasIndex(u => u.Username).IsUnique();
        });
    }
}
