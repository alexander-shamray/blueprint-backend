using System.Net;
using System.Net.Sockets;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

public sealed class ResolverGuardTests
{
    // Past DNS's 63 characters to a label, so every system refuses it without asking the network.
    private static readonly string BareName = new('a', 64);

    [Theory]
    [InlineData("catalog-api", true)]
    [InlineData("localhost", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("redis.invalid", false)]
    [InlineData("", false)]
    public void Only_a_bare_name_of_another_machine_is_refused(string name, bool refused)
    {
        ResolverGuard.NamesAnotherMachineBare(name).ShouldBe(refused);
    }

    [Fact]
    public void The_machines_own_name_is_not_refused()
    {
        ResolverGuard.NamesAnotherMachineBare(Dns.GetHostName()).ShouldBeFalse();
    }

    [Fact]
    public async Task A_run_that_asks_for_a_bare_name_fails_and_names_it()
    {
        (int exit, string output) = await RunAskingAsync(BareName);

        exit.ShouldNotBe(0, output);
        output.ShouldContain($"asked the system's resolver for {BareName}");
    }

    [Fact]
    public async Task A_run_that_asks_for_localhost_passes()
    {
        (int exit, string output) = await RunAskingAsync("localhost");

        exit.ShouldBe(0, output);
    }

    // The body of the runs above, in a process of its own; explicit, so no other run takes it.
    [Fact(Explicit = true)]
    public async Task A_name_is_asked_for()
    {
        string name = Environment.GetEnvironmentVariable(LoopbackGuardTests.GuardArgument).ShouldNotBeNull();

        try
        {
            await Dns.GetHostAddressesAsync(name, TestContext.Current.CancellationToken);
        }
        catch (SocketException)
        {
            // The refusal of a name nobody has; the guard reads the question.
        }
    }

    private static Task<(int Exit, string Output)> RunAskingAsync(string name) =>
        LoopbackGuardTests.RunExplicitAsync(typeof(ResolverGuardTests), nameof(A_name_is_asked_for), name);
}
