// Removed with: Catalog
using Microsoft.Extensions.Options;
using Shouldly;
using Web.Bff.ProductImages;
using Xunit;

namespace Web.Bff.Tests;

public partial class OptionsValidationTests
{
    /// <summary>ADR-106's store is a start-time requirement too: a host that cannot sign must not boot.</summary>
    [Theory]
    [InlineData("Endpoint")]
    [InlineData("Bucket")]
    [InlineData("Region")]
    [InlineData("AccessKey")]
    [InlineData("SecretKey")]
    public void The_host_refuses_to_start_without_each_store_value_and_names_it(string member)
    {
        OptionsValidationException refusal =
            Refusal(ObjectStoreOptions.SectionName, member).ShouldBeOfType<OptionsValidationException>();

        refusal.OptionsType.ShouldBe(typeof(ObjectStoreOptions));
        refusal.Message.ShouldContain(member);
    }
}
