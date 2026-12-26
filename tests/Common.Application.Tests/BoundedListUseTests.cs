using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Common.Application.Tests;

/// <summary>A rule runs on each element only through <see cref="BoundedListRules"/>, so it has a cap (§6.4).</summary>
public partial class BoundedListUseTests
{
    private const string Helper = "BoundedListRules.cs";

    // FluentValidation's second spelling is a ForEach given a rule; List's own takes a method or a statement.
    [GeneratedRegex(@"\bRuleForEach\s*[(<]|\bRuleFor\s*\((?:[^;](?!\bRuleFor\b))*?\.\s*ForEach\s*\(")]
    private static partial Regex Walk { get; }

    [Theory]
    [InlineData("RuleForEach(x => x.Lines).NotEmpty();")]
    [InlineData("validator\n    .RuleForEach (lines)")]
    [InlineData("RuleForEach<string>(x => x.Lines)")]
    [InlineData("RuleFor(x => x.Lines)\n    .NotNull()\n    .ForEach(line => line.NotEmpty());")]
    public void The_scan_below_matches_every_spelling_it_hunts(string rule) => Walk.IsMatch(rule).ShouldBeTrue();

    [Theory]
    [InlineData("this.RuleForList(x => x.Lines, Max, TooMany, each: line => line.NotEmpty());")]
    [InlineData("RuleFor(x => x.Lines).NotEmpty();\nlines.ForEach(l => l.Settle());")]
    [InlineData("ReturnedAtOnce().ForEach(r => r.Settle());")]
    public void The_scan_below_leaves_alone_what_it_does_not_hunt(string rule) => Walk.IsMatch(rule).ShouldBeFalse();

    [Fact]
    public void No_validator_in_src_walks_a_list_except_through_the_helper()
    {
        string source = Path.Combine(RepositoryRoot(), "src");
        string[] walking =
        [
            .. Directory
                .EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
                .Where(path => Walk.IsMatch(File.ReadAllText(path)))
                .Select(path => Path.GetFileName(path))
        ];

        // The helper is itself a match, so a scan that read nothing fails too.
        walking.ShouldBe([Helper], "a list is walked by RuleForList, which skips its elements once it is over its cap");
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Platform.slnx")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new InvalidOperationException($"No Platform.slnx above '{AppContext.BaseDirectory}'.");
    }
}
