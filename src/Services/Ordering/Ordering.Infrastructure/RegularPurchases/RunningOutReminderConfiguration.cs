using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.RegularPurchases;

/// <summary>One row a customer with a profile (ADR-364).</summary>
internal sealed class RunningOutReminderConfiguration : IEntityTypeConfiguration<RunningOutReminder>
{
    public void Configure(EntityTypeBuilder<RunningOutReminder> builder)
    {
        builder.ToTable("RunningOutReminders", "ordering");

        builder.HasKey(r => r.Id);
        builder
            .Property(r => r.Id)
            .HasConversion(id => id.Value, value => new CustomerId(value))
            .HasColumnName("CustomerId")
            .ValueGeneratedNever();

        builder.Property(r => r.Reminded).HasJsonList();
        builder.Property(r => r.Version).IsRowVersion();

        // What RunningOutReminderService seeks.
        builder.HasIndex(r => r.DueAt).HasFilter("[DueAt] IS NOT NULL");

        // What ForgottenPurchaseService seeks.
        builder.HasIndex(r => r.LastBoughtAt);
    }
}
