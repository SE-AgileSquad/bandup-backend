using BandUp.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Identity;

public sealed class PendingRegistrationConfiguration : IEntityTypeConfiguration<PendingRegistration>
{
    public void Configure(EntityTypeBuilder<PendingRegistration> builder)
    {
        builder.ToTable("pending_registrations", UserConfiguration.Schema, table =>
        {
            table.HasCheckConstraint("registration_identity_check", "verification_id <> '00000000-0000-0000-0000-000000000000'::uuid AND code_version <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("registration_times_check", "expires_at > created_at AND code_issued_at >= created_at AND code_expires_at > code_issued_at AND code_expires_at <= expires_at AND updated_at >= code_issued_at");
            table.HasCheckConstraint("registration_attempts_check", "failed_attempts BETWEEN 0 AND 5");
            table.HasCheckConstraint("registration_state_check", "(consumed_at IS NULL AND user_id IS NULL) OR (consumed_at IS NOT NULL AND user_id IS NOT NULL AND consumed_at >= code_issued_at AND consumed_at < code_expires_at AND failed_attempts < 5 AND invalidated_at IS NULL)");
            table.HasCheckConstraint("registration_secrets_check", "((consumed_at IS NOT NULL OR invalidated_at IS NOT NULL) AND password_hash IS NULL AND code_mac IS NULL) OR (consumed_at IS NULL AND invalidated_at IS NULL AND password_hash IS NOT NULL AND code_mac IS NOT NULL AND length(password_hash) > 0 AND code_mac ~ '^[0-9a-f]{64}$')");
            table.HasCheckConstraint("registration_terminal_times_check", "(consumed_at IS NULL OR consumed_at <= updated_at) AND (invalidated_at IS NULL OR (invalidated_at >= created_at AND invalidated_at <= updated_at))");
            table.HasCheckConstraint("registration_text_check", "length(btrim(email::text)) > 0 AND email::text = btrim(email::text) AND length(btrim(display_name)) > 0");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Email).HasColumnType("citext").HasMaxLength(320).IsRequired();
        builder.Property(x => x.DisplayName).HasMaxLength(60).IsRequired();
        builder.Property(x => x.PasswordHash).HasMaxLength(200);
        builder.Property(x => x.CodeMac).HasMaxLength(64);
        builder.Property<uint>("Version").IsRowVersion().HasColumnName("xmin");
        builder.HasIndex(x => x.VerificationId).IsUnique();
        builder.HasIndex(x => x.Email);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
