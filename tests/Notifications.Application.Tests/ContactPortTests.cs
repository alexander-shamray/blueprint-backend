using System.Reflection;
using Notifications.Application.Contacts;
using Shouldly;
using Xunit;

namespace Notifications.Application.Tests;

public class ContactPortTests
{
    [Fact]
    public void A_lookup_is_found_or_no_such_customer_and_nothing_else()
    {
        typeof(ContactLookup)
            .GetNestedTypes()
            .Where(t => t.IsSubclassOf(typeof(ContactLookup)))
            .Select(t => t.Name)
            .ShouldBe(
                ["Found", "NoSuchCustomer"],
                ignoreOrder: true,
                "a fault is an exception, so an owner that is down can never reach a row as an absence");
    }

    [Fact]
    public void A_found_contact_carries_the_mailbox_the_locale_and_the_number_and_nothing_else_the_owner_offered()
    {
        // ADR-052: Keycloak's user representation carries a name and attributes nobody asked for.
        typeof(ContactLookup.Found)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ShouldBe(["Email", "Locale", "Number"], ignoreOrder: true);
    }

    [Fact]
    public void A_found_contact_prints_neither_its_mailbox_nor_its_number()
    {
        ContactLookup.Found found = new("aigerim@example.test", "kk", "+99900000001");

        found.ToString().ShouldNotContain("aigerim", Case.Insensitive, "§13.4: a log takes the ids, never the mailbox");
        found.ToString().ShouldNotContain("999", Case.Insensitive);
    }

    [Fact]
    public void A_stored_contact_prints_neither_its_mailbox_nor_its_number()
    {
        ContactRecord record = new("aigerim@example.test", "kk", "+99900000001", DateTimeOffset.UnixEpoch);

        record.ToString().ShouldNotContain("aigerim", Case.Insensitive);
        record.ToString().ShouldNotContain("999", Case.Insensitive);
    }

    [Theory]
    [InlineData("+77010000000", true)]
    [InlineData("+9990000", true)]
    [InlineData("+999000000000000", true)]
    [InlineData("+9990000000000000", false)]
    [InlineData("+999000", false)]
    [InlineData("77010000000", false)]
    [InlineData("+07010000000", false)]
    [InlineData("+7 701 000 00 00", false)]
    [InlineData("+7701000000\n", false)]
    [InlineData("+٧٧٠١٠٠٠٠٠٠٠", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_number_is_e164_or_it_is_none(string? value, bool number)
    {
        PhoneNumber.IsOne(value).ShouldBe(number);
    }
}
