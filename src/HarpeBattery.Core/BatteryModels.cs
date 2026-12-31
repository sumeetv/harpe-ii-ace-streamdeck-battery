using System.Text.Json;

namespace HarpeBattery.Core;

public enum MouseConnectionMode
{
    None,
    Wireless24G,
    WiredUsb
}

public enum MousePowerState
{
    Disconnected,
    Online,
    Charging,
    Sleeping
}

public sealed record BatterySnapshot(
    int? Percent,
    bool IsCharging,
    MouseConnectionMode ConnectionMode,
    MousePowerState State,
    DateTimeOffset UpdatedAtUtc,
    string? RawHex = null,
    string? Diagnostics = null)
{
    public static BatterySnapshot Disconnected(string? diagnostics = null) =>
        new(null, false, MouseConnectionMode.None, MousePowerState.Disconnected, DateTimeOffset.UtcNow, null, diagnostics);
}

public sealed record ParsedBatteryPacket(
    int Percent,
    bool IsCharging,
    bool LooksAsleep);

public sealed class ProtocolConfig
{
    public int VendorId { get; set; } = 0x0B05;
    public int DongleProductId { get; set; } = 0x1AD0;
    public int WiredProductId { get; set; } = 0x1C69;
    public int BootloaderProductId { get; set; } = 0x1C6A;

    /// <summary>
    /// Command bytes written immediately after the leading Report ID byte.
    /// Default ASUS ROG read-only battery query: 0x12, 0x07.
    /// </summary>
    public byte[] CommandBytes { get; set; } = [0x12, 0x07];

    /// <summary>
    /// Optional forced Output Report ID. When null, descriptor-declared Output Report IDs (and 0x00 fallback) are used.
    /// </summary>
    public byte? ForceReportId { get; set; }

    /// <summary>
    /// Byte index of battery percentage (0-100) relative to the start of the response report buffer
    /// (where index 0 is the Report ID and index 1..2 is typically 0x12, 0x07).
    /// </summary>
    public int BatteryByteIndex { get; set; } = 5;

    /// <summary>
    /// Byte index of charging status flag (&gt; 0 means charging) relative to the response report buffer.
    /// </summary>
    public int ChargingByteIndex { get; set; } = 10;

    /// <summary>
    /// Optional secondary byte index to also inspect for charging flag if firmware places it elsewhere.
    /// </summary>
    public int? AlternateChargingByteIndex { get; set; }

    /// <summary>
    /// HID read/write timeout in milliseconds.
    /// </summary>
    public int TimeoutMs { get; set; } = 500;

    public static ProtocolConfig LoadOrDefault(string? filePath, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new ProtocolConfig();
        }

        try
        {
            string json = File.ReadAllText(filePath);
            var loaded = JsonSerializer.Deserialize<ProtocolConfig>(
                json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (loaded is not null)
            {
                if (loaded.CommandBytes is null || loaded.CommandBytes.Length == 0)
                {
                    loaded.CommandBytes = [0x12, 0x07];
                }

                if (loaded.TimeoutMs < 100)
                {
                    loaded.TimeoutMs = 500;
                }

                log?.Invoke($"Loaded custom protocol config from '{filePath}'.");
                return loaded;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"Failed to load '{filePath}' ({ex.Message}); using default ASUS ROG Harpe II Ace protocol.");
        }

        return new ProtocolConfig();
    }
}
