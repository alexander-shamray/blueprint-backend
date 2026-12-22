using Common.Application;

namespace Catalog.Application.Products.Imports;

/// <summary>Imports a call's records one after another, each that changes something in a unit of work of its own
/// (§6.3, ADR-362).</summary>
internal static class ImportBatch
{
    /// <summary>The most records one call holds.</summary>
    public const int MaxRecords = 500;

    /// <param name="isHeld">Whether the product already has all the record says, which then costs no unit.</param>
    public static async Task<Result<ImportResult>> RunAsync<TRecord>(
        IDispatcher dispatcher,
        Guid sellerId,
        IReadOnlyList<TRecord> records,
        Func<TRecord, string> externalIdOf,
        Func<TRecord, ImportState, bool> isHeld,
        Func<TRecord, Task<Result<ImportedProduct>>> importAsync,
        CancellationToken ct)
    {
        // Read once and unlocked: a call sent again after its deadline goes on from where the last one stopped.
        IReadOnlyDictionary<string, ImportState> states = await dispatcher.QueryAsync(
            new GetImportStatesQuery(sellerId, [.. records.Select(externalIdOf).Where(IdentifierRules.IsExternalId)]),
            ct);

        // Ordinal, as the identifier's column compares (ADR-283).
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<ImportAnswer> answers = new(records.Count);

        foreach (TRecord record in records)
        {
            string externalId = externalIdOf(record);
            Result<ImportedProduct> imported;
            if (!seen.Add(externalId))
                imported = Result.Failure<ImportedProduct>(ProductErrors.ExternalIdRepeated);
            else if (states.TryGetValue(externalId, out ImportState? state) && isHeld(record, state))
                imported = Result.Success(state.Unchanged());
            else
                imported = await importAsync(record);

            answers.Add(ImportAnswer.Of(externalId, imported));
        }

        return Result.Success(new ImportResult(answers));
    }
}
