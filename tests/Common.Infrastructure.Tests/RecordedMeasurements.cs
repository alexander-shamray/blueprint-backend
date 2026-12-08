using System.Diagnostics.Metrics;

namespace Common.Infrastructure.Tests;

/// <summary>One factory's meter through a <see cref="MeterListener"/>, since a meter name is process-wide.</summary>
internal sealed class RecordedMeasurements : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<Measurement> _taken = [];
    private readonly Lock _gate = new();

    public RecordedMeasurements(IMeterFactory factory, string meterName)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == meterName && ReferenceEquals(instrument.Meter.Scope, factory))
                listener.EnableMeasurementEvents(instrument);
        };

        // Both shapes, since the meter carries double histograms and a long counter.
        _listener.SetMeasurementEventCallback<double>(
            (instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<long>(
            (instrument, value, tags, _) => Record(instrument, value, tags));

        _listener.Start();
    }

    internal sealed record Measurement(string Instrument, double Value, KeyValuePair<string, object?>[] Tags)
    {
        public string? Tag(string name) =>
            Tags.FirstOrDefault(t => t.Key == name).Value?.ToString();
    }

    /// <summary>Asks the observable instruments for their values, which nothing pushes.</summary>
    public void Collect() => _listener.RecordObservableInstruments();

    /// <summary>Every measurement one instrument took, in order.</summary>
    public IReadOnlyList<Measurement> For(string instrument)
    {
        lock (_gate)
            return [.. _taken.Where(m => m.Instrument == instrument)];
    }

    public void Dispose() => _listener.Dispose();

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        // The span cannot escape the callback, so it is copied before the lock.
        KeyValuePair<string, object?>[] copied = [.. tags];

        lock (_gate)
            _taken.Add(new Measurement(instrument.Name, value, copied));
    }
}
