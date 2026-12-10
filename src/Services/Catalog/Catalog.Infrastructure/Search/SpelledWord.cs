namespace Catalog.Infrastructure.Search;

/// <summary>A word in <see cref="SearchText"/>'s one spelling, and the text's letters it was folded from.</summary>
public readonly record struct SpelledWord(string Shown, string Word);
