// Removed with: Privacy
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <content>The login that may erase a customer, which goes with the service that does.</content>
public partial class RealmImportTests
{
    [Fact]
    public void The_privacy_login_holds_the_erasure_permission_and_nothing_else()
    {
        // Held by this login alone, so demo's list stays the one that cannot destroy a customer's records (ADR-092).
        PermissionsOf("privacy").ShouldBe(["privacy:erase"]);
        ShouldSignInWithItsOwnName("privacy");
    }
}
