using System.Collections.Frozen;

namespace PowerHub.Domain;

/// <summary>
/// The values of one meter at one moment. Immutable and complete in itself.
/// <para>
/// It tells three cases apart, and every consumer must keep them apart: a quantity with a value;
/// a quantity the meter type offers but whose value is <b>unknown</b> right now (<c>null</c>);
/// and a quantity the meter type does <b>not offer</b> (absent). Unknown is never zero.
/// </para>
/// </summary>
public sealed class MeterReading
{
    private readonly FrozenDictionary<MeterQuantity, double?> _values;

    /// <param name="key">The meter.</param>
    /// <param name="timestamp">When the reading was completed.</param>
    /// <param name="values">
    /// One entry per quantity the meter type offers; <c>null</c> for unknown. A value that is not
    /// a finite number is stored as unknown.
    /// </param>
    public MeterReading(MeterKey key, DateTimeOffset timestamp, IEnumerable<KeyValuePair<MeterQuantity, double?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        Key = key;
        Timestamp = timestamp;
        _values = values.ToFrozenDictionary(
            pair => pair.Key,
            pair => pair.Value is { } value && double.IsFinite(value) ? value : (double?)null);
    }

    public MeterKey Key { get; }

    public DateTimeOffset Timestamp { get; }

    /// <summary>The quantities the meter type offers, known or not.</summary>
    public IReadOnlyCollection<MeterQuantity> Quantities => _values.Keys;

    public bool Offers(MeterQuantity quantity) => _values.ContainsKey(quantity);

    /// <summary>
    /// The value of a quantity. <c>false</c> when the meter type does not offer it; <c>true</c>
    /// with a <c>null</c> value when it is offered but unknown.
    /// </summary>
    public bool TryGet(MeterQuantity quantity, out double? value) => _values.TryGetValue(quantity, out value);

    /// <summary>The value of a quantity, or <c>null</c> when it is unknown or not offered.</summary>
    public double? this[MeterQuantity quantity] => _values.GetValueOrDefault(quantity);
}
