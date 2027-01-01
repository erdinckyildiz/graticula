using System.Text.Json;

namespace Graticula.Host.Field;

/// <summary>An organisation's setting for location sharing — ADR-398 §5.3.</summary>
/// <param name="Enabled">Whether members may share their location at all.</param>
/// <param name="Days">How many days a position is kept.</param>
/// <param name="Seconds">The seconds between two positions.</param>
internal sealed record FieldSettings(bool Enabled = false, int Days = 30, int Seconds = 30)
{
    /// <summary>The name the setting is kept under, one for each organisation.</summary>
    public const string Name = "field";

    public const int MostDays = 365;
    public const int LeastSeconds = 10;
    public const int MostSeconds = 600;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What is kept, and off where nothing is or it cannot be read.</summary>
    public static FieldSettings Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return new FieldSettings();
        }

        try
        {
            FieldSettings read = JsonSerializer.Deserialize<FieldSettings>(stored, Json) ?? new FieldSettings();
            return read.Wrong is null ? read : new FieldSettings();
        }
        catch (JsonException)
        {
            return new FieldSettings();
        }
    }

    /// <summary>What is wrong with it, or null.</summary>
    public string? Wrong => this switch
    {
        { Days: < 1 or > MostDays } => "Positions are kept for 1 to 365 days.",
        { Seconds: < LeastSeconds or > MostSeconds } => "The time between two positions is 10 to 600 seconds.",
        _ => null,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}
