// Removed with the last of: Catalog, Inventory
using Common.Infrastructure.Identity;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <content>The grant the host presents on a hop of its own (§11.5).</content>
public partial class OptionsValidationTests
{
    /// <summary>The host's own registration refuses the blank credential, and its failure names the member.</summary>
    [Theory]
    [InlineData("ClientId")]
    [InlineData("ClientSecret")]
    [InlineData("Scope")]
    public void The_host_refuses_to_start_without_each_credential_and_names_it(string member)
    {
        OptionsValidationException refusal =
            Refusal(ServiceIdentityOptions.SectionName, member).ShouldBeOfType<OptionsValidationException>();

        refusal.OptionsType.ShouldBe(typeof(ServiceIdentityOptions));
        refusal.Message.ShouldContain(member);
    }
}
