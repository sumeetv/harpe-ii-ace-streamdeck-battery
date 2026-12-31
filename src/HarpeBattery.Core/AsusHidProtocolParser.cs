using System.Globalization;
using System.Text;

namespace HarpeBattery.Core;

public static class AsusHidProtocolParser
{
    /// <summary>
    /// Builds a zero-padded HID output report buffer starting with ReportID followed by command bytes.
    /// </summary>
    public static byte[] BuildBatteryQuery(byte reportId, int outputReportLength, ProtocolConfig config)
    {
        if (outputReportLength <= config.CommandBytes.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(outputReportLength),
                $"Output report length ({outputReportLength}) must exceed command length ({config.CommandBytes.Length}).");
        }

        byte[] buffer = new byte[outputReportLength];
        buffer[0] = reportId;
        Array.Copy(config.CommandBytes, 0, buffer, 1, config.CommandBytes.Length);
        return buffer;
    }

    /// <summary>
    /// Parses an ASUS ROG mouse HID battery response buffer.
    /// Supports both direct [ReportId, 0x12, 0x07, ...] echoes and receiver-shifted [ReportId, channel, 0x12, 0x07, ...] echoes.
    /// </summary>
    public static bool TryParseBatteryResponse(
        ReadOnlySpan<byte> response,
        ProtocolConfig config,
        MouseConnectionMode connectionMode,
        out ParsedBatteryPacket result)
    {
        result = default!;

        if (response.Length < 6)
        {
            return false;
        }

        // Detect command echo offset (normally index 1 for [ReportId, 0x12, 0x07, ...],
        // or index 2 if a wireless receiver prepends an extra framing/channel byte).
        int echoOffset = FindCommandEchoOffset(response, config.CommandBytes);
        int shift = echoOffset >= 1 ? echoOffset - 1 : 0;

        int batteryIdx = config.BatteryByteIndex + shift;
        int chargingIdx = config.ChargingByteIndex + shift;
        int? altChargingIdx = config.AlternateChargingByteIndex.HasValue
            ? config.AlternateChargingByteIndex.Value + shift
            : null;

        if (batteryIdx < 0 || batteryIdx >= response.Length)
        {
            return false;
        }

        // If we did not see the command echo at all, reject unrelated HID input packets (e.g. stray motion/events).
        if (echoOffset < 0)
        {
            return false;
        }

        byte rawBattery = response[batteryIdx];

        bool chargingFlag =
            (chargingIdx >= 0 && chargingIdx < response.Length && response[chargingIdx] > 0 && response[chargingIdx] != 0xFF) ||
            (altChargingIdx.HasValue && altChargingIdx.Value >= 0 && altChargingIdx.Value < response.Length &&
             response[altChargingIdx.Value] > 0 && response[altChargingIdx.Value] != 0xFF);

        // Some ASUS firmware reports 0xFF or 0% with no charging flag when the wireless mouse is asleep/off behind a plugged-in dongle.
        if (rawBattery == 0xFF || (rawBattery == 0 && !chargingFlag && connectionMode == MouseConnectionMode.Wireless24G))
        {
            result = new ParsedBatteryPacket(0, false, LooksAsleep: true);
            return true;
        }

        // Valid percentage range is 0..100.
        if (rawBattery > 100)
        {
            return false;
        }

        // When connected directly over USB-C and below 100%, the mouse is actively receiving charge even if a firmware variant omits the flag.
        bool isCharging = chargingFlag || (connectionMode == MouseConnectionMode.WiredUsb && rawBattery < 100);

        result = new ParsedBatteryPacket(rawBattery, isCharging, LooksAsleep: false);
        return true;
    }

    public static string FormatHex(ReadOnlySpan<byte> data, int maxBytes = 24)
    {
        int len = Math.Min(data.Length, maxBytes);
        var sb = new StringBuilder(len * 3);
        for (int i = 0; i < len; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[i].ToString("X2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static int FindCommandEchoOffset(ReadOnlySpan<byte> response, byte[] commandBytes)
    {
        if (commandBytes.Length == 0)
        {
            return 1;
        }

        // Search offsets 1 and 2 (immediately after Report ID, or 1-byte receiver prefix)
        for (int offset = 1; offset <= 2; offset++)
        {
            if (offset + commandBytes.Length > response.Length)
            {
                break;
            }

            bool match = true;
            for (int j = 0; j < commandBytes.Length; j++)
            {
                if (response[offset + j] != commandBytes[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return offset;
            }
        }

        return -1;
    }
}
