using System.Text.Json.Serialization;

namespace HarpeBattery.Core;

public sealed class PluginSettings
{
    public const string StyleRing = "ring";
    public const string StyleBattery = "battery";
    public const string StyleMinimal = "minimal";

    [JsonPropertyName("pollIntervalMinutes")]
    public int PollIntervalMinutes { get; set; } = 5;

    [JsonPropertyName("lowBatteryThreshold")]
    public int LowBatteryThreshold { get; set; } = 20;

    [JsonPropertyName("displayStyle")]
    public string DisplayStyle { get; set; } = StyleRing;

    public PluginSettings Normalized()
    {
        int poll = PollIntervalMinutes switch
        {
            5 or 10 or 15 or 30 => PollIntervalMinutes,
            < 5 => 5,
            > 30 => 30,
            _ => PollIntervalMinutes
        };

        int threshold = Math.Clamp(LowBatteryThreshold, 5, 50);

        string style = DisplayStyle?.Trim().ToLowerInvariant() switch
        {
            StyleBattery => StyleBattery,
            StyleMinimal => StyleMinimal,
            _ => StyleRing
        };

        return new PluginSettings
        {
            PollIntervalMinutes = poll,
            LowBatteryThreshold = threshold,
            DisplayStyle = style
        };
    }
}
