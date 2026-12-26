using System.Collections;
using FluentValidation;
using FluentValidation.Results;
using Shouldly;
using Xunit;

namespace Common.Application.Tests;

/// <summary>§6.4's rule on a list: nothing past its count is judged once the count is over its cap.</summary>
public class BoundedListRulesTests
{
    private const int Max = 3;

    private static string[] Failures(IReadOnlyList<string?>? names) =>
        [.. new BasketValidator().Validate(new Basket(names)).Errors.Select(Described)];

    private static string Described(ValidationFailure failure) => $"{failure.PropertyName}: {failure.ErrorMessage}";

    [Fact]
    public void A_list_over_its_cap_is_one_failure_and_no_element_is_read()
    {
        Counted names = new(Max + 1);

        Failures(names).ShouldBe(["Names: Too many."]);
        names.Read.ShouldBe(0);
    }

    [Fact]
    public void A_list_at_its_cap_is_judged_whole_and_element_by_element() =>
        Failures(["", "a", "a"]).ShouldBe(["Names: Repeated.", "Names[0]: Empty."], ignoreOrder: true);

    [Fact]
    public void A_list_within_its_rules_passes() => Failures(["a", "b", "c"]).ShouldBeEmpty();

    [Fact]
    public void A_missing_list_is_left_to_the_rule_that_says_whether_it_may_be() => Failures(null).ShouldBeEmpty();

    private sealed record Basket(IReadOnlyList<string?>? Names);

    private sealed class BasketValidator : AbstractValidator<Basket>
    {
        public BasketValidator() =>
            this.RuleForList(
                x => x.Names,
                Max,
                "Too many.",
                each: name => name.NotEmpty().WithMessage("Empty."),
                whole: () => RuleFor(x => x.Names)
                    .Must(names => names!.Distinct().Count() == names!.Count)
                    .WithMessage("Repeated."));
    }

    private sealed class Counted(int count) : IReadOnlyList<string?>, ICollection<string?>
    {
        public int Read { get; private set; }

        public int Count => count;

        public bool IsReadOnly => true;

        public string? this[int index] => Next();

        public IEnumerator<string?> GetEnumerator() => Enumerable.Range(0, count).Select(_ => Next()).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(string? item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool Contains(string? item) => throw new NotSupportedException();

        public void CopyTo(string?[] array, int arrayIndex) => throw new NotSupportedException();

        public bool Remove(string? item) => throw new NotSupportedException();

        private string? Next()
        {
            Read++;
            return null;
        }
    }
}
