using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Assistant.Protocol;
using Common.Assistant.Providers;
using Shouldly;

namespace Common.Assistant.Anthropic.Tests;

/// <summary>
/// The provider's events from recorded stream bodies (AI assistant design §14), through the SDK's own parser and a
/// stand-in for the network. The bodies follow the Messages API's documented stream, written by hand: there is no
/// recording from a live credential here.
/// </summary>
public sealed class StreamTests
{
    private static AnthropicProvider Provider(FakeHttp http) =>
        new(http.Client(), AnthropicSettings.Default, TimeProvider.System);

    [Fact]
    public async Task Text_is_relayed_as_it_arrives_and_the_usage_counts_cache_writes_as_input_and_reads_as_cached()
    {
        FakeHttp http = new FakeHttp().Stream("text-with-cache");

        List<ProviderEvent> events = await Provider(http).Played(Given.Request(new UserMessage("where are the logs?")));

        events.OfType<TextDelta>().Select(t => t.Text).ShouldBe(["The logs are on ", "the Logs screen."]);
        // 12 fresh input tokens and 100 written to the cache are the request's own; the 300 read from it are reported
        // apart.
        events.OfType<UsageReport>().Single().Usage.ShouldBe(new Usage(Input: 112, Output: 25, Cached: 300));
        events.Last().ShouldBe(new RoundEnd(ProviderStop.Done));
    }

    [Fact]
    public async Task A_tool_call_is_emitted_once_its_input_is_whole_and_the_reasoning_is_kept_as_an_opaque_payload()
    {
        FakeHttp http = new FakeHttp().Stream("thinking-and-tool");

        List<ProviderEvent> events = await Provider(http).Played(Given.Request(new UserMessage("open the logs")));

        ToolCall call = events.OfType<ToolCall>().Single();
        call.Id.ShouldBe("toolu_01Open");
        call.Name.ShouldBe("open_screen");
        call.Input.ToJsonString().ShouldBe("""{"path":"logs"}""");

        JsonObject thinking = events.OfType<Opaque>().Single().Payload.AsObject();
        thinking["type"]!.GetValue<string>().ShouldBe("thinking");
        thinking["thinking"]!.GetValue<string>().ShouldBe("The user wants the logs; open the Logs screen.");
        thinking["signature"]!.GetValue<string>().ShouldBe("EqQBCkYIARgCKkD-signature-bytes==");

        // The reasoning is complete before the call it led to, and the usage and the end close the round.
        events.IndexOf(events.OfType<Opaque>().Single()).ShouldBeLessThan(events.IndexOf(call));
        events.OfType<UsageReport>().Single().Usage.ShouldBe(new Usage(Input: 40, Output: 67, Cached: 512));
        events.Last().ShouldBe(new RoundEnd(ProviderStop.Done));
    }

    [Fact]
    public async Task A_tool_that_streams_no_arguments_is_called_with_an_empty_object()
    {
        FakeHttp http = new FakeHttp().Stream("tool-without-arguments");

        List<ProviderEvent> events = await Provider(http).Played(Given.Request(new UserMessage("how is the stack?")));

        ToolCall call = events.OfType<ToolCall>().Single();
        call.Name.ShouldBe("stack_status");
        call.Input.Count.ShouldBe(0);
    }

    [Fact]
    public async Task A_refusal_ends_the_round_refused_with_the_providers_category()
    {
        FakeHttp http = new FakeHttp().Stream("refusal");

        List<ProviderEvent> events = await Provider(http).Played(Given.Request(new UserMessage("something declined")));

        events.OfType<TextDelta>().ShouldBeEmpty();
        events.Last().ShouldBe(new RoundEnd(ProviderStop.Refused, "cyber"));
    }

    [Fact]
    public async Task A_refusal_that_cuts_a_tool_input_short_is_still_a_refusal_not_a_broken_input()
    {
        FakeHttp http = new FakeHttp().Stream("tool-cut-by-refusal");

        List<ProviderEvent> events = await Provider(http).Played(Given.Request(new UserMessage("open the logs")));

        events.OfType<ToolCall>().ShouldBeEmpty();
        events.Last().ShouldBe(new RoundEnd(ProviderStop.Refused, "cyber"));
    }

    // Each parses, and throws at the first read of the object: by then the call would be in the history for good.
    [Theory]
    [InlineData("tool-input-repeats-a-name")]
    [InlineData("tool-input-half-character")]
    public async Task A_tool_input_no_later_read_would_take_fails_the_round_and_is_never_a_call(string stream)
    {
        FakeHttp http = new FakeHttp().Stream(stream);
        List<ProviderEvent> events = [];

        await Should.ThrowAsync<JsonException>(async () =>
        {
            await foreach (ProviderEvent value in Provider(http).TurnAsync(
                Given.Request(new UserMessage("open the logs")),
                TestContext.Current.CancellationToken))
            {
                events.Add(value);
            }
        });

        events.OfType<ToolCall>().ShouldBeEmpty();
        events.OfType<RoundEnd>().ShouldBeEmpty();
    }

    [Fact]
    public async Task Redacted_reasoning_is_kept_whole_for_the_next_request()
    {
        FakeHttp http = new FakeHttp().Stream("redacted-thinking");

        List<ProviderEvent> events = await Provider(http).Played(Given.Request(new UserMessage("hello")));

        JsonObject redacted = events.OfType<Opaque>().Single().Payload.AsObject();
        redacted["type"]!.GetValue<string>().ShouldBe("redacted_thinking");
        redacted["data"]!.GetValue<string>().ShouldStartWith("EmwKAhgBEgy3va3pzix");
        events.OfType<TextDelta>().Single().Text.ShouldBe("Done.");
    }

    [Fact]
    public async Task A_delta_that_repeats_the_cache_figures_does_not_count_a_cache_write_twice()
    {
        FakeHttp http = new FakeHttp().Stream("cumulative-usage");

        List<ProviderEvent> events = await Provider(http).Played(Given.Request(new UserMessage("hello")));

        // The delta repeats the write and the read but leaves input_tokens out: the start's 12 and the 100 written,
        // once.
        events.OfType<UsageReport>().Single().Usage.ShouldBe(new Usage(Input: 112, Output: 25, Cached: 300));
    }

    [Fact]
    public async Task A_stream_that_ends_before_message_stop_is_a_failed_round_not_a_finished_one()
    {
        FakeHttp http = new FakeHttp().Stream("truncated");

        await Should.ThrowAsync<IOException>(() => Provider(http).Played(Given.Request(new UserMessage("hello"))));
    }

    // The round is billed from message_start, so the core must hear of it before any block a break can cut short.
    [Fact]
    public async Task A_round_broken_inside_its_first_tool_call_has_already_said_it_started()
    {
        FakeHttp http = new FakeHttp().Stream("broken-in-tool");
        List<ProviderEvent> events = [];

        await Should.ThrowAsync<IOException>(async () =>
        {
            await foreach (ProviderEvent value in Provider(http).TurnAsync(
                Given.Request(new UserMessage("open the logs")),
                CancellationToken.None))
            {
                events.Add(value);
            }
        });

        events.ShouldBe([new RoundStarted()]);
    }

    [Fact]
    public async Task A_reply_stopped_at_the_output_limit_fails_the_round_after_its_text_rather_than_ending_done()
    {
        FakeHttp http = new FakeHttp().Stream("max-tokens");
        List<ProviderEvent> events = [];

        IOException cut = await Should.ThrowAsync<IOException>(async () =>
        {
            await foreach (ProviderEvent value in Provider(http).TurnAsync(
                Given.Request(new UserMessage("how is the stack?")),
                TestContext.Current.CancellationToken))
            {
                events.Add(value);
            }
        });

        cut.Message.ShouldContain("max_tokens");
        events.OfType<TextDelta>().ShouldNotBeEmpty();
        events.OfType<RoundEnd>().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_tool_call_cut_off_at_the_output_limit_reports_the_usage_and_names_the_limit_not_the_json()
    {
        FakeHttp http = new FakeHttp().Stream("tool-cut-at-max-tokens");
        List<ProviderEvent> events = [];

        IOException cut = await Should.ThrowAsync<IOException>(async () =>
        {
            await foreach (ProviderEvent value in Provider(http).TurnAsync(
                Given.Request(new UserMessage("open the logs")),
                TestContext.Current.CancellationToken))
            {
                events.Add(value);
            }
        });

        cut.Message.ShouldContain("max_tokens");
        events.OfType<ToolCall>().ShouldBeEmpty();
        events.OfType<UsageReport>().Single().Usage.ShouldBe(new Usage(Input: 40, Output: 2048, Cached: 512));
    }

    // The API leaves out the call that broke its strict schema and may keep the calls before it, which must not run.
    [Fact]
    public async Task A_reply_that_broke_a_strict_schema_fails_the_round_so_the_calls_it_kept_never_run()
    {
        FakeHttp http = new FakeHttp().Stream("schema-enforcement-failed");
        List<ProviderEvent> events = [];

        IOException broken = await Should.ThrowAsync<IOException>(async () =>
        {
            await foreach (ProviderEvent value in Provider(http).TurnAsync(
                Given.Request(new UserMessage("open the logs")),
                TestContext.Current.CancellationToken))
            {
                events.Add(value);
            }
        });

        broken.Message.ShouldContain("schema_enforcement_failed");
        events.OfType<ToolCall>().Single().Id.ShouldBe("toolu_01Open");
        events.OfType<UsageReport>().Single().Usage.ShouldBe(new Usage(Input: 40, Output: 67, Cached: 512));
        events.OfType<RoundEnd>().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_rejected_request_surfaces_as_the_exception_the_session_turns_into_an_error_event()
    {
        FakeHttp http = new FakeHttp().Status(
            System.Net.HttpStatusCode.TooManyRequests,
            """{"type":"error","error":{"type":"rate_limit_error","message":"slow down"}}""");

        await Should.ThrowAsync<Exception>(() => Provider(http).Played(Given.Request(new UserMessage("hello"))));
    }
}
