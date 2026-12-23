using System.Diagnostics.CodeAnalysis;

namespace PowerHub.Domain;

/// <summary>
/// A meter's stable name inside the hub, chosen by the user: 1 to 32 characters, lower-case
/// letters, digits and <c>_</c>. It becomes part of every topic and id an output publishes, which
/// is why its shape is this narrow and why it is not derived from anything that can change.
/// </summary>
public readonly record struct MeterKey
{
    public const int MaxLength = 32;

    /// <summary>What a valid key looks like, for error messages.</summary>
    public const string Rule = "1 to 32 characters: lower-case letters (a-z), digits and '_'";

    private readonly string? _value;

    private MeterKey(string value) => _value = value;

    public string Value => _value ?? throw new InvalidOperationException("An uninitialised MeterKey has no value.");

    public static bool IsValid([NotNullWhen(true)] string? value)
    {
        if (value is null || value.Length is 0 or > MaxLength)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryParse([NotNullWhen(true)] string? value, out MeterKey key)
    {
        if (IsValid(value))
        {
            key = new MeterKey(value);
            return true;
        }

        key = default;
        return false;
    }

    public static MeterKey Parse(string? value)
        => TryParse(value, out var key)
            ? key
            : throw new FormatException($"'{value}' is not a valid meter key ({Rule}).");

    public override string ToString() => _value ?? "";
}
