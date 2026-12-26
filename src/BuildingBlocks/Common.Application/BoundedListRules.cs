using System.Linq.Expressions;
using FluentValidation;
using FluentValidation.Internal;

namespace Common.Application;

/// <summary>The one way a rule runs on each element, since with no cap it costs a failure an element (§6.4).</summary>
public static class BoundedListRules
{
    /// <summary>Caps <paramref name="list"/>, and judges its elements only while it is within the cap.</summary>
    /// <remarks>A missing list passes: whether it may be missing is a rule of the validator's own (§6.4).</remarks>
    /// <param name="tooMany">The one failure of a list over <paramref name="max"/>.</param>
    /// <param name="each">The rules on one element.</param>
    /// <param name="whole">Adds the rules that read every element, such as one on duplicates.</param>
    public static void RuleForList<T, TElement>(
        this AbstractValidator<T> validator,
        Expression<Func<T, IReadOnlyList<TElement>?>> list,
        int max,
        string tooMany,
        Action<IRuleBuilderInitialCollection<T, TElement>> each,
        Action? whole = null)
    {
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(each);

        // From FluentValidation's cache, as a rule's own is: compiling here would cost every validator built.
        Func<T, IReadOnlyList<TElement>?> read =
            AccessorCache<T>.GetCachedAccessor(list.GetMember(), list, cachePrefix: nameof(RuleForList));
        Expression<Func<T, IEnumerable<TElement>?>> elements =
            Expression.Lambda<Func<T, IEnumerable<TElement>?>>(list.Body, list.Parameters);

        validator.RuleFor(list).Must(values => values is null || values.Count <= max).WithMessage(tooMany);
        validator.When(
            instance => read(instance) is { } values && values.Count <= max,
            () =>
            {
                whole?.Invoke();
                each(validator.RuleForEach(elements));
            });
    }
}
