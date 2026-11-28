using BandUp.Domain.Billing;
using BandUp.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Billing;

public sealed class PurchaseOrderConfiguration : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> builder)
    {
        builder.ToTable("purchase_orders", "billing", table =>
        {
            table.HasCheckConstraint("purchase_order_quantity_check", "credits > 0 AND amount_minor > 0");
            table.HasCheckConstraint("purchase_order_currency_check", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint("purchase_order_identity_check", "user_id <> '00000000-0000-0000-0000-000000000000'::uuid AND request_id <> '00000000-0000-0000-0000-000000000000'::uuid AND package_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("purchase_order_times_check", "expires_at > created_at AND updated_at >= created_at");
            table.HasCheckConstraint("purchase_order_status_check", "payment_status IN ('Pending', 'Succeeded', 'Failed', 'Cancelled', 'Expired')");
            table.HasCheckConstraint("purchase_order_resolution_check", "(payment_status = 'Pending' AND payment_resolved_at IS NULL) OR (payment_status <> 'Pending' AND payment_resolved_at IS NOT NULL AND payment_resolved_at >= created_at AND payment_resolved_at <= updated_at)");
            table.HasCheckConstraint("purchase_order_expiry_check", "payment_status <> 'Expired' OR payment_resolved_at >= expires_at");
            table.HasCheckConstraint("purchase_order_text_check", "length(btrim(package_name)) > 0 AND provider ~ '^[A-Za-z0-9_-]+$' AND (payment_reference IS NULL OR (length(btrim(payment_reference)) > 0 AND payment_reference = btrim(payment_reference) AND payment_reference !~ '[[:cntrl:]]'))");
            table.HasCheckConstraint("purchase_order_payment_check", "payment_status NOT IN ('Succeeded', 'Failed', 'Cancelled') OR (payment_reference IS NOT NULL AND payment_resolved_at < expires_at)");
            table.HasCheckConstraint("purchase_order_fulfillment_check", "(fulfilled_at IS NULL AND credit_ledger_entry_id IS NULL) OR (fulfilled_at IS NOT NULL AND credit_ledger_entry_id IS NOT NULL AND payment_status = 'Succeeded' AND fulfilled_at >= payment_resolved_at AND fulfilled_at <= updated_at)");
        });
        builder.HasKey(order => order.Id);
        builder.Property(order => order.PackageName).HasMaxLength(CreditPackage.MaxNameLength).IsRequired();
        builder.Property(order => order.Currency).HasMaxLength(3).IsRequired();
        builder.Property(order => order.Provider).HasMaxLength(PurchaseOrder.MaxProviderLength).IsRequired();
        builder.Property(order => order.PaymentReference).HasMaxLength(PurchaseOrder.MaxPaymentReferenceLength);
        builder.Property(order => order.PaymentStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property<uint>("Version").IsRowVersion().HasColumnName("xmin");
        builder.Ignore(order => order.IsFulfilled);
        builder.HasIndex(order => new { order.UserId, order.RequestId }).IsUnique().HasDatabaseName("ux_purchase_order_user_request");
        builder.HasIndex(order => new { order.Provider, order.PaymentReference }).IsUnique()
            .HasFilter("payment_reference IS NOT NULL").HasDatabaseName("ux_purchase_order_provider_reference");
        builder.HasIndex(order => new { order.UserId, order.CreatedAt, order.Id });
        builder.HasOne<User>().WithMany().HasForeignKey(order => order.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CreditLedgerEntry>().WithMany().HasForeignKey(order => order.CreditLedgerEntryId).OnDelete(DeleteBehavior.Restrict);
    }
}
