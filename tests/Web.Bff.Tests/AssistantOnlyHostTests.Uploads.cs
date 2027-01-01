// Removed with: Catalog
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.ProductImages;
using Xunit;

namespace Web.Bff.Tests;

public sealed partial class AssistantOnlyHostTests
{
    [Fact]
    public void The_assistant_release_registers_no_upload_signer()
    {
        using AssistantFactory factory = Alone();

        factory.Services.GetService<ProductImageUploads>().ShouldBeNull("no route here signs an upload");
    }
}
