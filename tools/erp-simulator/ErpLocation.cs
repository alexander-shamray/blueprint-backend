using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ErpSimulator;

/// <summary>One location: its batches, the reads of them under way, and the sales it was sent.</summary>
internal sealed partial class ErpLocation
{
    // Enough for a caller that starts a read over; an older one is answered as no longer held.
    private const int HeldReads = 4;

    private readonly ChangeLog<Row> _batches = new();
    private readonly Dictionary<long, Sent> _documents = [];
    private readonly List<Read> _reads = [];
    private readonly Func<string, bool> _knowsProduct;
    private readonly TimeProvider _time;
    private long _accepted;

    public ErpLocation(
        IEnumerable<Catalogue.Batch> stock,
        Catalogue.Batch change,
        Func<string, bool> knowsProduct,
        TimeProvider time)
    {
        _knowsProduct = knowsProduct;
        _time = time;

        foreach (Catalogue.Batch batch in stock)
        {
            DateTimeOffset? expiry =
                batch.ExpiresInDays is { } days ? time.GetUtcNow().AddDays(days) : null;
            Set(new Row(batch.ExternalId, batch.Code, batch.Quantity, expiry));
        }

        _batches.Script(() => Set(new Row(change.ExternalId, change.Code, change.Quantity, null)));
    }

    private sealed record Row(string ExternalId, string Batch, decimal Quantity, DateTimeOffset? Expiry);

    private sealed record Read(Guid Id, bool Snapshot, Stock[] Items, long Through, DateTimeOffset AsOf, long End);

    private sealed record Sent(JsonNode Body, Refusal? Refusal, IReadOnlyList<(string Key, decimal Quantity)> Taken)
    {
        public bool Returned { get; set; }
    }

    /// <summary>Whether a text is a quantity as the protocol writes one.</summary>
    public static bool IsQuantity(string text) =>
        QuantityPattern().IsMatch(text) &&
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);

    /// <summary>A page of a read already under way, or null where it is no longer held.</summary>
    public StockPage? Continue(Guid readId, int offset, bool snapshot, int limit)
    {
        Read? read = _reads.Find(r => r.Id == readId && r.Snapshot == snapshot);

        return read is null || offset > read.Items.Length ? null : PageOf(read, offset, limit);
    }

    /// <summary>The first page of a new read, or null where no change is at the position yet.</summary>
    public StockPage? Start(long position, bool snapshot, int limit)
    {
        if (position > _batches.Last)
            return null;

        // Used-up batches are left out of a snapshot, and are how a read of changes says a batch is gone.
        IEnumerable<Row> rows = snapshot
            ? _batches.Records.Where(row => row.Quantity > 0)
            : _batches.After(position).Select(entry => entry.Value);
        Stock[] items = [.. rows.Select(row => new Stock(row.ExternalId, row.Batch, Text(row.Quantity), row.Expiry))];
        Read read = new(Guid.CreateVersion7(), snapshot, items, _accepted, _time.GetUtcNow(), _batches.Last);

        _reads.Add(read);
        if (_reads.Count > HeldReads)
            _reads.RemoveAt(0);

        return PageOf(read, 0, limit);
    }

    /// <summary>Takes a sale, and gives its answer: whether it was taken now, or why it is refused.</summary>
    public (int Status, Refusal? Refusal, bool First) Put(long number, JsonNode body, Document document)
    {
        if (_documents.TryGetValue(number, out Sent? before))
        {
            return JsonNode.DeepEquals(before.Body, body)
                ? (StatusOf(before.Refusal), before.Refusal, false)
                : (StatusCodes.Status409Conflict, null, false);
        }

        Refusal? refusal = RefusalOf(number, document);
        _documents[number] = new Sent(body.DeepClone(), refusal, refusal is null ? Take(document) : []);
        if (refusal is null)
            _accepted = number;

        return (StatusOf(refusal), refusal, true);
    }

    public Refusal? PutStatus(long number, string status)
    {
        if (!_documents.TryGetValue(number, out Sent? sent) || sent.Refusal is not null)
            return new Refusal("unknown-document", $"No sale was posted under the number {number}.");

        if (status == "cancelled" && !sent.Returned)
        {
            sent.Returned = true;
            foreach ((string key, decimal quantity) in sent.Taken)
                Move(key, quantity);
        }

        return null;
    }

    private static int StatusOf(Refusal? refusal) =>
        refusal is null ? StatusCodes.Status204NoContent : StatusCodes.Status422UnprocessableEntity;

    private Refusal? RefusalOf(long number, Document document)
    {
        if (number < _accepted)
            return new Refusal("out-of-order", $"The sale {_accepted} is already posted.");

        foreach (Line line in document.Lines)
        {
            if (!_knowsProduct(line.ExternalId))
                return new Refusal("unknown-product", $"There is no product {line.ExternalId}.");
            if (line.ExternalId == Catalogue.Refused)
                return new Refusal("other", $"No sale of {line.ExternalId} is ever posted.");
            if (line.Batches.FirstOrDefault(b => !_batches.Holds(Key(line.ExternalId, b.Batch))) is { } unknown)
                return new Refusal("unknown-batch", $"There is no batch {unknown.Batch} of {line.ExternalId} here.");
        }

        return null;
    }

    /// <summary>Lowers the batches the packer named, then the rest from the earliest to expire.</summary>
    private List<(string Key, decimal Quantity)> Take(Document document)
    {
        List<(string Key, decimal Quantity)> taken = [];

        foreach (Line line in document.Lines)
        {
            decimal left = Number(line.Quantity);
            foreach (TakenBatch named in line.Batches)
                left -= TakeFrom(Key(line.ExternalId, named.Batch), Number(named.Quantity));

            Row[] rest = [.. _batches.Records
                .Where(row => row.ExternalId == line.ExternalId)
                .OrderBy(row => row.Expiry ?? DateTimeOffset.MaxValue)];
            foreach (Row row in rest)
                left -= TakeFrom(Key(row.ExternalId, row.Batch), left);
        }

        return taken;

        // Never below zero: a shelf holds no less than nothing, whatever was sold off it.
        decimal TakeFrom(string key, decimal wanted)
        {
            decimal quantity = Math.Min(wanted, _batches.Get(key).Quantity);
            if (quantity <= 0)
                return 0;

            Move(key, -quantity);
            taken.Add((key, quantity));

            return quantity;
        }
    }

    private void Move(string key, decimal by)
    {
        Row row = _batches.Get(key);
        Set(row with { Quantity = row.Quantity + by });
    }

    private void Set(Row row) => _batches.Set(Key(row.ExternalId, row.Batch), row);

    private static StockPage PageOf(Read read, int offset, int limit)
    {
        Stock[] items = [.. read.Items.Skip(offset).Take(limit)];
        int reached = offset + items.Length;
        bool more = reached < read.Items.Length;

        return new StockPage(
            items,
            more ? Cursor.OfPage(read.Id, reached) : Cursor.OfChange(read.End),
            more,
            read.Id,
            read.Through,
            read.AsOf);
    }

    private static string Key(string externalId, string batch) => $"{externalId}\n{batch}";

    private static string Text(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);

    private static decimal Number(string quantity) =>
        decimal.Parse(quantity, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(0|[1-9][0-9]*)(\.[0-9]{1,3})?\z")]
    private static partial Regex QuantityPattern();
}
