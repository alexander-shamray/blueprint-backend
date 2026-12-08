using Notifications.Application.Sms;
using Shouldly;
using Xunit;

namespace Notifications.Application.Tests;

public class SmsPortTests
{
    [Fact]
    public void A_message_is_accepted_or_refused_and_nothing_else()
    {
        typeof(SmsResult)
            .GetNestedTypes()
            .Where(t => t.IsSubclassOf(typeof(SmsResult)))
            .Select(t => t.Name)
            .ShouldBe(
                ["Accepted", "Refused"],
                ignoreOrder: true,
                "a fault is an exception, so a provider's outage can never reach a row as a refusal");
    }

    [Fact]
    public void A_message_prints_its_notice_and_neither_its_number_nor_its_text()
    {
        OutboundSms message = new(Guid.CreateVersion7(), "+99900000001", "Order 42.", DateTimeOffset.UnixEpoch);

        string printed = message.ToString();

        printed.ShouldContain(message.NotificationId.ToString());
        printed.ShouldNotContain("+999", Case.Insensitive, "§13.4: a log takes the ids, never the number");
        printed.ShouldNotContain("Order 42", Case.Insensitive);
    }
}
