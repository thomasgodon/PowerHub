using System.Text;
using System.Text.Json;
using PowerHub.Domain;

namespace PowerHub.Infrastructure.Mqtt;

/// <summary>
/// A device's values as the JSON document on its state topic: one flat object, a key per
/// quantity its meter type offers, in the catalogue's order.
/// <para>
/// Three cases are kept apart. A value: a JSON number, rounded. Offered but unknown:
/// <c>null</c>, never <c>0</c>. Not offered by the meter type: no key at all.
/// </para>
/// <para>
/// The same values always give the same text, because "publish when it changed" compares text.
/// </para>
/// </summary>
internal static class MqttStateDocument
{
    /// <param name="entries">The rows of the quantities the device's meter type offers (<see cref="QuantityCatalogue.For"/>).</param>
    /// <param name="reading">The device's latest reading; null when it has none.</param>
    public static string Build(IReadOnlyList<QuantityEntry> entries, MeterReading? reading)
    {
        ArgumentNullException.ThrowIfNull(entries);

        using var buffer = new MemoryStream(capacity: 512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            foreach (var entry in entries)
            {
                if (reading is not null && reading.TryGet(entry.Quantity, out var value) && value is { } number)
                {
                    writer.WriteNumber(entry.Key, Round(number, entry.Decimals));
                }
                else
                {
                    writer.WriteNull(entry.Key);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>
    /// Rounds half away from zero, on the number as a person would write it: 1.005 A is
    /// 1.01 A, although the nearest binary number lies a hair below. Minus zero is zero.
    /// </summary>
    internal static double Round(double value, int decimals)
    {
        // Through decimal, which keeps the fifteen digits a double is good for. Far outside
        // anything a meter reports the type does not reach, and the digits do not matter.
        var rounded = Math.Abs(value) < 1e15
            ? (double)Math.Round((decimal)value, decimals, MidpointRounding.AwayFromZero)
            : Math.Round(value, decimals, MidpointRounding.AwayFromZero);

        return rounded == 0 ? 0 : rounded;
    }
}
