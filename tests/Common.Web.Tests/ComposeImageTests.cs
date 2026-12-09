using Common.TestSupport;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>What <see cref="ComposeImage"/> reads out of a baseline shaped like §14.1's.</summary>
public class ComposeImageTests
{
    private static readonly string[] Baseline =
    [
        "services:",
        "  sql:",
        "    environment:",
        "      ACCEPT_EULA: \"Y\"",
        "    # a comment between keys",
        "",
        "    image: engine:pinned",
        "",
        "  # a comment between services",
        "  cache:",
        "    image: cache:7",
        "  broker:",
        "    build:",
        "      context: broker",
        "volumes:",
        "  data:"
    ];

    [Theory]
    [InlineData("sql", "engine:pinned")]
    [InlineData("cache", "cache:7")]
    public void A_service_reads_the_image_under_its_own_key(string service, string image) =>
        ComposeImage.Of(service, Baseline).ShouldBe(image);

    [Theory]
    [InlineData("absent")]
    [InlineData("broker")]
    [InlineData("data")]
    public void A_service_with_no_image_of_its_own_is_refused_not_given_its_neighbours(string service) =>
        Should
            .Throw<InvalidOperationException>(() => ComposeImage.Of(service, Baseline))
            .Message.ShouldContain(service);

    [Theory]
    [InlineData("sql")]
    [InlineData("redis-cache")]
    [InlineData("redis-coordination")]
    [InlineData("sms-simulator")]
    public void The_shipped_baseline_names_an_image_for_every_service_a_fixture_starts(string service) =>
        ComposeImage.Of(service).ShouldNotBeNullOrWhiteSpace();

    [Fact]
    public void A_build_context_reads_the_one_image_its_dockerfile_starts_from() =>
        ComposeImage
            .BaseOf(["# FROM in a comment is no stage", "", "from broker:4.1-alpine", "RUN true"])
            .ShouldBe("broker:4.1-alpine");

    [Theory]
    [InlineData("RUN true")]
    [InlineData("FROM builder:1 AS build", "FROM broker:4.1-alpine")]
    public void A_dockerfile_with_no_single_base_is_refused_not_guessed_at(params string[] dockerfile) =>
        Should
            .Throw<InvalidOperationException>(() => ComposeImage.BaseOf(dockerfile))
            .Message.ShouldContain("base images");

    [Fact]
    public void The_last_stage_is_the_image_a_multi_stage_dockerfile_runs() =>
        ComposeImage
            .LastBaseOf(["FROM builder:1@sha256:00 AS build", "RUN true", "FROM runtime:2", "COPY --from=build a b"])
            .ShouldBe("runtime:2");

    [Fact]
    public void A_dockerfile_with_no_stage_has_no_last_one() =>
        Should
            .Throw<InvalidOperationException>(() => ComposeImage.LastBaseOf(["RUN true"]))
            .Message.ShouldContain("no base image");

    [Fact]
    public void The_keycloak_fixtures_run_the_stock_image_the_phone_sign_in_image_is_built_on() =>
        ComposeImage.Keycloak().ShouldStartWith("quay.io/keycloak/keycloak:");

    [Fact]
    public void The_shipped_broker_context_starts_from_a_stock_broker_image() =>
        ComposeImage.BaseOf("rabbitmq").ShouldStartWith("rabbitmq:");
}
