using Common.Application;
using Common.Contracts.Payments.V1;
using Payments.Application;
using Payments.Application.Intents.AuthorisePayment;
using Payments.Application.Intents.AuthoriseSupplement;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Refunds;

namespace Payments.Infrastructure.Messaging;

/// <summary>§3.2's accepted command at the wire; a contract no placed order makes is refused (§9.8).</summary>
public sealed class AuthorisePaymentMapper : ICommandMessageMapper<AuthorisePayment, AuthorisePaymentCommand>
{
    public AuthorisePaymentCommand Map(AuthorisePayment message)
    {
        // No record will ever exist for it, so the handler would ride the whole redelivery ladder.
        if (message.OrderId == Guid.Empty)
            throw new ContractMappingException($"An empty order id on {nameof(AuthorisePayment)}.");

        // Zero is a valid total, and goes to the provider, whose answer decides.
        if (message.Amount < 0)
            throw new ContractMappingException($"A negative amount on {nameof(AuthorisePayment)}.");

        // Before the amount, whose minor units are the currency's (ADR-067).
        if (message.Currency is not { Length: 3 } || !message.Currency.All(char.IsAsciiLetterUpper))
        {
            throw new ContractMappingException(
                $"A currency that is not three upper-case letters on {nameof(AuthorisePayment)}.");
        }

        // Here, since the cancelled-order path records the amount without converting it to minor units.
        if (message.Amount >= PaymentAmounts.Ceiling ||
            PaymentAmounts.ToMinorUnits(message.Amount, message.Currency) is null)
        {
            throw new ContractMappingException(
                $"An amount beyond what Payments can record or send on {nameof(AuthorisePayment)}.");
        }

        // Absent, it is the first: a sender older than attempts names none (ADR-026).
        int attempt = message.Attempt ?? 1;
        if (attempt < 1)
            throw new ContractMappingException($"An attempt below one on {nameof(AuthorisePayment)}.");

        return new AuthorisePaymentCommand(message.OrderId, message.Amount, message.Currency, attempt);
    }
}

/// <summary>The end of an attempt at the wire, refused for what <see cref="AuthorisePaymentMapper"/> refuses.</summary>
public sealed class EndPaymentAttemptMapper : ICommandMessageMapper<EndPaymentAttempt, EndPaymentAttemptCommand>
{
    public EndPaymentAttemptCommand Map(EndPaymentAttempt message)
    {
        if (message.OrderId == Guid.Empty)
            throw new ContractMappingException($"An empty order id on {nameof(EndPaymentAttempt)}.");

        if (message.Attempt < 1)
            throw new ContractMappingException($"An attempt below one on {nameof(EndPaymentAttempt)}.");

        return new EndPaymentAttemptCommand(message.OrderId, message.Attempt);
    }
}

/// <summary>ADR-372's accepted command at the wire, held to what <see cref="AuthorisePaymentMapper"/> admits.</summary>
public sealed class AuthoriseSupplementaryPaymentMapper
    : ICommandMessageMapper<AuthoriseSupplementaryPayment, AuthoriseSupplementCommand>
{
    public AuthoriseSupplementCommand Map(AuthoriseSupplementaryPayment message)
    {
        if (message.OrderId == Guid.Empty)
            throw new ContractMappingException($"An empty order id on {nameof(AuthoriseSupplementaryPayment)}.");

        // Zero is the order's first payment, which AuthorisePayment alone asks for.
        if (message.Sequence < 1)
            throw new ContractMappingException($"A sequence below one on {nameof(AuthoriseSupplementaryPayment)}.");

        // Before the amount, whose minor units are the currency's (ADR-067).
        if (!RefundPaymentRules.IsCurrency(message.Currency))
        {
            throw new ContractMappingException(
                $"A currency that is not three upper-case letters on {nameof(AuthoriseSupplementaryPayment)}.");
        }

        // More than nothing, unlike a total: what is held already covers a supplement of nothing.
        if (!RefundPaymentRules.IsAmount(message.Amount, message.Currency))
        {
            throw new ContractMappingException(
                "An amount of nothing or less, or beyond what Payments can send, on " +
                $"{nameof(AuthoriseSupplementaryPayment)}.");
        }

        return new AuthoriseSupplementCommand(message.OrderId, message.Sequence, message.Amount, message.Currency);
    }
}

/// <summary>ADR-257's accepted command at the wire, held to what <see cref="AuthorisePaymentMapper"/> admits.</summary>
public sealed class CapturePaymentMapper : ICommandMessageMapper<CapturePayment, CapturePaymentCommand>
{
    public CapturePaymentCommand Map(CapturePayment message)
    {
        if (message.OrderId == Guid.Empty)
            throw new ContractMappingException($"An empty order id on {nameof(CapturePayment)}.");

        if (message.Amount < 0)
            throw new ContractMappingException($"A negative amount on {nameof(CapturePayment)}.");

        // Before the amount, whose minor units are the currency's (ADR-067).
        if (message.Currency is not { Length: 3 } || !message.Currency.All(char.IsAsciiLetterUpper))
        {
            throw new ContractMappingException(
                $"A currency that is not three upper-case letters on {nameof(CapturePayment)}.");
        }

        // Here, so an amount the provider's minor units cannot state is refused and never retried (§9.8).
        if (message.Amount >= PaymentAmounts.Ceiling ||
            PaymentAmounts.ToMinorUnits(message.Amount, message.Currency) is null)
        {
            throw new ContractMappingException(
                $"An amount beyond what Payments can record or send on {nameof(CapturePayment)}.");
        }

        return new CapturePaymentCommand(message.OrderId, message.Amount, message.Currency);
    }
}

/// <summary>ADR-258's accepted command at the wire, refused for what its HTTP route's validator refuses.</summary>
public sealed class RefundPaymentMapper : ICommandMessageMapper<RefundPayment, RefundPaymentCommand>
{
    public RefundPaymentCommand Map(RefundPayment message)
    {
        if (message.OrderId == Guid.Empty)
            throw new ContractMappingException($"An empty order id on {nameof(RefundPayment)}.");

        // The provider's idempotency identity, which an empty one would share with every sender that left it out.
        if (message.RefundId == Guid.Empty)
            throw new ContractMappingException($"An empty refund id on {nameof(RefundPayment)}.");

        // Before the amount, whose minor units are the currency's (ADR-067).
        if (!RefundPaymentRules.IsCurrency(message.Currency))
        {
            throw new ContractMappingException(
                $"A currency that is not three upper-case letters on {nameof(RefundPayment)}.");
        }

        if (!RefundPaymentRules.IsAmount(message.Amount, message.Currency))
        {
            throw new ContractMappingException(
                $"An amount of nothing or less, or beyond what Payments can send, on {nameof(RefundPayment)}.");
        }

        if (!RefundPaymentRules.IsReason(message.Reason))
            throw new ContractMappingException($"A reason that is no short printable code on {nameof(RefundPayment)}.");

        if (message.Sequence < 0)
            throw new ContractMappingException($"A sequence below zero on {nameof(RefundPayment)}.");

        // A null line stays one, for the rule to refuse: read here, it would be a fault the endpoint retries.
        RefundLine[]? lines =
            message.Lines?.Select(l => l is null ? null! : new RefundLine(l.LineId, l.Quantity, l.Amount)).ToArray();

        if (!RefundPaymentRules.AreLines(lines, message.Amount, message.Currency))
        {
            throw new ContractMappingException(
                $"Lines that no refund of an order could have on {nameof(RefundPayment)}.");
        }

        return new RefundPaymentCommand(
            message.OrderId,
            message.RefundId,
            message.Amount,
            message.Currency,
            message.Reason,
            lines,
            message.Sequence ?? 0);
    }
}
