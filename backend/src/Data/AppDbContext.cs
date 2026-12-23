using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Payer> Payers => Set<Payer>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Negotiation> Negotiations => Set<Negotiation>();
    public DbSet<NegotiationInvoice> NegotiationInvoices => Set<NegotiationInvoice>();
    public DbSet<NegotiationEvent> NegotiationEvents => Set<NegotiationEvent>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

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

        modelBuilder.Entity<Payer>(payer =>
        {
            payer.ToTable("Payers", t =>
            {
                t.HasCheckConstraint("CK_Payers_LimitQuota", "\"LimitQuota\" >= 0");
                t.HasCheckConstraint("CK_Payers_ReservedQuota", "\"ReservedQuota\" >= 0");
                t.HasCheckConstraint("CK_Payers_UsedQuota", "\"UsedQuota\" >= 0");
                // RN: el cupo disponible (Limit - Reserved - Used) nunca queda negativo.
                t.HasCheckConstraint("CK_Payers_QuotaWithinLimit",
                    "\"ReservedQuota\" + \"UsedQuota\" <= \"LimitQuota\"");
            });

            payer.HasKey(p => p.Id);
            payer.Property(p => p.Id).HasColumnType("bigint").UseIdentityByDefaultColumn();
            payer.Property(p => p.Code).HasColumnName("Payer").HasMaxLength(5).IsRequired();
            payer.Property(p => p.LimitQuota).HasColumnType(MoneyType).IsRequired();
            payer.Property(p => p.ReservedQuota).HasColumnType(MoneyType).IsRequired();
            payer.Property(p => p.UsedQuota).HasColumnType(MoneyType).IsRequired();

            // Clave alterna: crea la restriccion UNIQUE y permite que otras tablas referencien Payers.Payer.
            payer.HasAlternateKey(p => p.Code);
        });

        modelBuilder.Entity<Invoice>(invoice =>
        {
            invoice.ToTable("Invoices", t =>
                t.HasCheckConstraint("CK_Invoices_Status", "\"Status\" IN ('AVAILABLE', 'NEGOTIATED', 'BLOCKED')"));

            invoice.HasKey(i => i.Id);
            invoice.Property(i => i.Id).HasColumnType("bigint").UseIdentityByDefaultColumn();
            invoice.Property(i => i.Payer).HasMaxLength(5).IsRequired();
            invoice.Property(i => i.SupplierId).HasColumnType("bigint").IsRequired();
            invoice.Property(i => i.Code).HasColumnName("Invoice").HasMaxLength(7).IsRequired();
            invoice.Property(i => i.Amount).HasColumnType(MoneyType).IsRequired();
            invoice.Property(i => i.DueDate).HasColumnType("date").IsRequired();
            invoice.Property(i => i.Status).HasConversion<string>().HasColumnType("text").IsRequired();

            invoice.HasIndex(i => i.Code).IsUnique();

            invoice.HasOne<Payer>().WithMany()
                .HasForeignKey(i => i.Payer).HasPrincipalKey(p => p.Code)
                .OnDelete(DeleteBehavior.Restrict);
            invoice.HasOne<User>().WithMany()
                .HasForeignKey(i => i.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Negotiation>(negotiation =>
        {
            negotiation.ToTable("Negotiations", t =>
            {
                t.HasCheckConstraint("CK_Negotiations_Status", $"\"Status\" IN ({NegotiationStatusList})");
                // RN-07: el neto pagado al proveedor debe ser mayor que 0.
                t.HasCheckConstraint("CK_Negotiations_TotalNet_Positive", "\"TotalNet\" > 0");
                t.HasCheckConstraint("CK_Negotiations_TotalNet",
                    "\"TotalNet\" = \"TotalAmount\" - \"TotalDiscount\" - \"TotalCommission\"");
            });

            negotiation.HasKey(n => n.Id);
            negotiation.Property(n => n.Id).HasColumnType("bigint").UseIdentityByDefaultColumn();
            negotiation.Property(n => n.Payer).HasMaxLength(5).IsRequired();
            negotiation.Property(n => n.SupplierId).HasColumnType("bigint").IsRequired();
            negotiation.Property(n => n.Status).HasConversion<string>().HasColumnType("text").IsRequired();
            negotiation.Property(n => n.ValueDate).HasColumnType("date").IsRequired();
            negotiation.Property(n => n.TotalAmount).HasColumnType(MoneyType).IsRequired();
            negotiation.Property(n => n.TotalDiscount).HasColumnType(MoneyType).IsRequired();
            negotiation.Property(n => n.TotalCommission).HasColumnType(MoneyType).IsRequired();
            negotiation.Property(n => n.TotalNet).HasColumnType(MoneyType).IsRequired();
            negotiation.Property(n => n.QuotedAt).HasColumnType("timestamptz").IsRequired();
            negotiation.Property(n => n.ExpiresAt).HasColumnType("timestamptz").IsRequired();

            negotiation.HasOne<Payer>().WithMany()
                .HasForeignKey(n => n.Payer).HasPrincipalKey(p => p.Code)
                .OnDelete(DeleteBehavior.Restrict);
            negotiation.HasOne<User>().WithMany()
                .HasForeignKey(n => n.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<NegotiationInvoice>(line =>
        {
            line.ToTable("NegotiationInvoices");

            line.HasKey(l => new { l.NegotiationId, l.InvoiceId });
            line.Property(l => l.Amount).HasColumnType(MoneyType).IsRequired();
            line.Property(l => l.TermDays).HasColumnType("integer").IsRequired();
            line.Property(l => l.AnnualRate).HasColumnType("numeric(9, 6)").IsRequired();
            line.Property(l => l.Discount).HasColumnType(MoneyType).IsRequired();
            line.Property(l => l.Commission).HasColumnType(MoneyType).IsRequired();
            line.Property(l => l.Net).HasColumnType(MoneyType).IsRequired();

            line.HasOne(l => l.Negotiation).WithMany(n => n.Invoices)
                .HasForeignKey(l => l.NegotiationId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne(l => l.Invoice).WithMany()
                .HasForeignKey(l => l.InvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<NegotiationEvent>(evt =>
        {
            evt.ToTable("NegotiationEvents", t =>
            {
                t.HasCheckConstraint("CK_NegotiationEvents_EventType",
                    "\"EventType\" IN ('STATUS_CHANGED', 'PAYMENT_ATTEMPTED', 'PAYMENT_TRANSIENT_ERROR', 'PAYMENT_RESULT_UNKNOWN', 'PAYMENT_STATUS_CHECKED')");
                t.HasCheckConstraint("CK_NegotiationEvents_FromStatus", $"\"FromStatus\" IN ({NegotiationStatusList})");
                t.HasCheckConstraint("CK_NegotiationEvents_ToStatus", $"\"ToStatus\" IN ({NegotiationStatusList})");
            });

            evt.HasKey(e => e.Id);
            evt.Property(e => e.Id).HasColumnType("bigint").UseIdentityByDefaultColumn();
            evt.Property(e => e.EventType).HasConversion<string>().HasColumnType("text").IsRequired();
            // Nulo solo en el evento de creacion (RN-20: la negociacion no tenia estado anterior).
            evt.Property(e => e.FromStatus).HasConversion<string>().HasColumnType("text");
            evt.Property(e => e.ToStatus).HasConversion<string>().HasColumnType("text").IsRequired();
            evt.Property(e => e.Actor).HasColumnType("text").IsRequired();
            evt.Property(e => e.OccurredAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").IsRequired();
            evt.Property(e => e.CorrelationId).HasColumnType("text").IsRequired();

            evt.HasOne<Negotiation>().WithMany(n => n.Events)
                .HasForeignKey(e => e.NegotiationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IdempotencyRecord>(record =>
        {
            record.ToTable("IdempotencyRecords");

            // RN-18: la clave es unica por usuario; dos usuarios pueden usar el mismo valor sin chocar.
            record.HasKey(r => new { r.Key, r.UserId });
            record.Property(r => r.Key).HasColumnType("uuid");
            record.Property(r => r.UserId).HasColumnType("bigint");
            record.Property(r => r.RequestPath).HasColumnType("text").IsRequired();
            record.Property(r => r.StatusCode).HasColumnType("integer").IsRequired();
            record.Property(r => r.ResponseBody).HasColumnType("text").IsRequired();
            record.Property(r => r.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").IsRequired();
        });
    }

    /// <summary>
    /// RN-01: montos en USD con 2 decimales y aritmetica decimal exacta.
    /// </summary>
    private const string MoneyType = "numeric(18, 2)";

    private static readonly string NegotiationStatusList =
        string.Join(", ", Enum.GetNames<NegotiationStatus>().Select(s => $"'{s}'"));
}
