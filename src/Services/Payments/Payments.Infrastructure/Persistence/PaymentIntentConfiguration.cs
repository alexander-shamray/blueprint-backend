using Common.Contracts.Payments.V1;
using Common.Infrastructure.Tracing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payments.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Infrastructure.Persistence;

internal sealed class PaymentIntentConfiguration : IEntityTypeConfiguration<PaymentIntent>
{
    public void Configure(EntityTypeBuilder<PaymentIntent> builder)
    {
        builder.ToTable("PaymentIntents", "payments");

        // ADR-372: the identity is these two columns, which the constructor makes it of.
        builder.Ignore(i => i.Id);
        builder.HasKey(i => new { i.Order, i.Sequence });
        builder
            .Property(i => i.Order)
            .HasColumnName("OrderId")
            .HasConversion(id => id.Value, value => new OrderId(value))
            .ValueGeneratedNever();

        // The default is the release before's, which inserts an order's first payment and names no sequence (§7.4).
        builder.Property(i => i.Sequence).HasDefaultValue(0).ValueGeneratedNever();

        // §7.2: an enum a reader of the database should be able to name.
        builder.Property(i => i.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(i => i.UndoneStart).HasConversion<string>().HasMaxLength(16);

        builder.Property(i => i.Amount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);
        builder.Property(i => i.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);

        // A configured name, held to ADR-212's set at start, so plain ASCII.
        builder.Property(i => i.Channel).HasMaxLength(ProviderLimits.MaxChannelNameLength).IsUnicode(false);

        // Both widths are enforced by the adapter before a verdict exists, so nothing these columns refuse arrives.
        // Binary, as the log's event id is (ADR-245): a provider's id that differs by case is another payment.
        builder
            .Property(i => i.Reference)
            .HasMaxLength(PaymentLimits.MaxReferenceLength)
            .UseCollation("Latin1_General_BIN2");
        builder.Property(i => i.DeclineReason).HasMaxLength(ProviderLimits.MaxReasonLength);

        // ADR-257: what was taken, at the scale of what was held, and a refused capture's reason at a decline's width.
        builder.Property(i => i.CapturedAmount).HasPrecision(PaymentAmounts.Precision, PaymentAmounts.Scale);
        builder.Property(i => i.CaptureFailureReason).HasMaxLength(ProviderLimits.MaxReasonLength);

        // ADR-325: the domain draws the key; the default draws one for a row written before it, or by a script.
        builder.Property(i => i.RefundIdKey).HasDefaultValueSql("NEWID()");

        // The domain keeps the action as three private values and hands it out whole.
        builder.Property<string?>("ActionKind").HasMaxLength(PaymentAction.MaxKindLength).IsUnicode(false);
        builder.Property<string?>("ActionValue").HasMaxLength(PaymentAction.MaxValueLength);
        builder.Property<DateTimeOffset?>("ActionExpiresAt");
        builder.Ignore(i => i.Action);

        // ADR-241: a notification names its payment by reference. Not unique: what a provider repeats is not this
        // table's to refuse, and the lookup matches a reference only when one intent holds it.
        builder
            .HasIndex(i => new { i.Channel, i.Reference })
            .HasFilter("[Reference] IS NOT NULL")
            .HasDatabaseName("IX_PaymentIntents_Channel_Reference");

        // ADR-252: the reconciliation loop's claim, as Shipping's is. The lease and the attempts are the claim's
        // own and no part of the aggregate; the index holds only the rows a check is still owed for.
        builder.Property<DateTimeOffset?>("LockedUntil");
        builder.Property<int>("CheckAttempts").HasDefaultValue(0);
        builder
            .HasIndex(i => i.NextCheckAt)
            .IncludeProperties("LockedUntil")
            .HasFilter("[NextCheckAt] IS NOT NULL")
            .HasDatabaseName("IX_PaymentIntents_NextCheckAt");

        // §9.4's hop through this table: the trace that last made a check owed, which each check links to.
        StagedTraceColumns.Map(builder);

        // ADR-281: the overdue gauge counts unreported payments on delivery by age, and the table is never purged.
        builder
            .HasIndex(i => i.CreatedAt)
            .HasFilter("[Status] = N'OnDelivery' AND [CaptureFailedAt] IS NULL")
            .HasDatabaseName("IX_PaymentIntents_OnDelivery");

        builder.Property(i => i.Version).HasColumnName("RowVersion").IsRowVersion();

        builder.Ignore(i => i.DomainEvents);
    }
}
