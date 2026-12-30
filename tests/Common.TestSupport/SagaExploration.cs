using Shouldly;

namespace Common.TestSupport;

/// <summary>One step of a sequence.</summary>
/// <param name="Actor">Who took the message, or acted.</param>
/// <param name="Received">The message taken; null where nobody was sent one.</param>
/// <param name="ToSaga">Whether the saga took it, so <see cref="SagaReplay"/> delivers it.</param>
/// <param name="Sent">What the saga sent or published, in order.</param>
public sealed record SagaStep(
    string Actor,
    object? Received,
    string Outcome,
    bool ToSaga,
    IReadOnlyList<object> Sent)
{
    public override string ToString() =>
        Received is null ? $"{Actor}: {Outcome}" : $"{Actor} takes {Received.GetType().Name}: {Outcome}";
}

/// <summary>A rule broken, and the shortest sequence that breaks it.</summary>
public sealed record SagaLoss(string Rule, IReadOnlyList<SagaStep> Steps, string Ending);

/// <summary>What a search visited and what it found.</summary>
/// <param name="Endings">What the surroundings held at each rest, each once.</param>
public sealed record SagaExploration(
    bool IsComplete,
    int Situations,
    long Steps,
    IReadOnlyList<SagaLoss> Losses,
    IReadOnlySet<string> Endings)
{
    /// <summary>Fails on a loss nobody recorded, on a recorded one that is gone, and on an incomplete search.</summary>
    public void ShouldFindOnly(params string[] known)
    {
        IsComplete.ShouldBeTrue(ToString());
        Losses.Select(loss => loss.Rule).ShouldBe(known, ignoreOrder: true, ToString());
    }

    public override string ToString()
    {
        List<string> lines =
        [
            IsComplete
                ? $"Every order was tried: {Situations} situations, {Steps} steps."
                : $"The search is incomplete: it stopped at {Situations} situations, {Steps} steps."
        ];

        foreach (SagaLoss loss in Losses)
        {
            lines.Add($"{loss.Rule}, in {loss.Steps.Count} steps:");
            lines.AddRange(loss.Steps.Index().Select(step => $"  {step.Index + 1}. {step.Item}"));
            lines.Add($"  ends as {loss.Ending}");
        }

        return string.Join(Environment.NewLine, lines);
    }
}
