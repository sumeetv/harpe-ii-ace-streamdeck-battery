using HidSharp;
using HidSharp.Reports;

namespace HarpeBattery.Core;

public interface IMouseBatteryReader
{
    BatterySnapshot ReadBattery(BatterySnapshot? previousSnapshot = null);
}

/// <summary>
/// Reads ASUS ROG Harpe II Ace battery telemetry over Windows HID (2.4 GHz SpeedNova 8K dongle and wired USB-C).
/// Opens the HID stream only for the brief millisecond read and closes it immediately to stay friendly with
/// mouse sleep, Windows USB selective suspend, and ASUS GearLink.
/// </summary>
public sealed class AsusHidBatteryReader : IMouseBatteryReader
{
    private readonly ProtocolConfig _config;
    private readonly Action<string>? _log;

    public AsusHidBatteryReader(ProtocolConfig? config = null, Action<string>? log = null)
    {
        _config = config ?? new ProtocolConfig();
        _log = log;
    }

    public BatterySnapshot ReadBattery(BatterySnapshot? previousSnapshot = null)
    {
        var candidates = DiscoverCandidateEndpoints();
        if (candidates.Count == 0)
        {
            return BatterySnapshot.Disconnected("No Harpe II Ace dongle (1AD0) or wired mouse (1C69) detected.");
        }

        bool sawDongleEndpoint = candidates.Any(c => c.ConnectionMode == MouseConnectionMode.Wireless24G);
        string? lastDiagnostics = null;
        string? lastRawHex = null;

        // Candidates are ordered with Wired USB-C first, then 2.4 GHz dongle.
        foreach (var candidate in candidates)
        {
            if (TryQueryEndpoint(candidate, out var parsed, out var rawHex, out var diag))
            {
                lastRawHex = rawHex;
                lastDiagnostics = diag;

                if (parsed.LooksAsleep)
                {
                    // Keep checking remaining endpoints in case another interface responds with live data.
                    continue;
                }

                var powerState = parsed.IsCharging ? MousePowerState.Charging : MousePowerState.Online;
                return new BatterySnapshot(
                    Percent: parsed.Percent,
                    IsCharging: parsed.IsCharging,
                    ConnectionMode: candidate.ConnectionMode,
                    State: powerState,
                    UpdatedAtUtc: DateTimeOffset.UtcNow,
                    RawHex: rawHex,
                    Diagnostics: diag);
            }

            if (!string.IsNullOrWhiteSpace(diag))
            {
                lastDiagnostics = diag;
            }
        }

        // Dongle is physically plugged in, but the mouse did not answer (deep sleep / switched off).
        // Retain last known percentage so the Stream Deck displays a clean "Sleeping" state instead of 0%.
        if (sawDongleEndpoint)
        {
            return new BatterySnapshot(
                Percent: previousSnapshot?.Percent,
                IsCharging: false,
                ConnectionMode: MouseConnectionMode.Wireless24G,
                State: MousePowerState.Sleeping,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                RawHex: lastRawHex,
                Diagnostics: lastDiagnostics ?? "Dongle detected, mouse appears asleep or powered off.");
        }

        return BatterySnapshot.Disconnected(lastDiagnostics ?? "No responsive vendor HID endpoint found.");
    }

    private List<EndpointCandidate> DiscoverCandidateEndpoints()
    {
        var results = new List<EndpointCandidate>();

        IEnumerable<HidDevice> devices;
        try
        {
            devices = DeviceList.Local.GetHidDevices(_config.VendorId);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"HID enumeration failed: {ex.Message}");
            return results;
        }

        foreach (var device in devices)
        {
            if (device.ProductID == _config.BootloaderProductId)
            {
                continue;
            }

            MouseConnectionMode mode = device.ProductID == _config.WiredProductId
                ? MouseConnectionMode.WiredUsb
                : device.ProductID == _config.DongleProductId
                    ? MouseConnectionMode.Wireless24G
                    : MouseConnectionMode.None;

            if (mode == MouseConnectionMode.None)
            {
                continue;
            }

            int maxIn = SafeCall(device.GetMaxInputReportLength, 0);
            int maxOut = SafeCall(device.GetMaxOutputReportLength, 0);
            if (maxIn <= 0 || maxOut <= _config.CommandBytes.Length)
            {
                continue;
            }

            if (!TryInspectVendorEndpoint(device, maxOut, out var outputReports))
            {
                continue;
            }

            results.Add(new EndpointCandidate(device, mode, maxIn, maxOut, outputReports));
        }

        // Prefer Wired USB-C first (when both cable and dongle are plugged in, cable gives live charging data),
        // then prefer larger report buffers (typically 64/65-byte vendor protocol channel).
        return results
            .OrderBy(r => r.ConnectionMode == MouseConnectionMode.WiredUsb ? 0 : 1)
            .ThenByDescending(r => r.MaxOut)
            .ThenBy(r => r.Device.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool TryInspectVendorEndpoint(
        HidDevice device,
        int maxOut,
        out List<(byte ReportId, int Length)> outputReports)
    {
        outputReports = new List<(byte ReportId, int Length)>();

        try
        {
            ReportDescriptor descriptor = device.GetReportDescriptor();

            bool isVendorUsagePage = descriptor.DeviceItems
                .SelectMany(item => item.Usages.GetAllValues())
                .Any(usage => (usage >> 16) >= 0xFF00);

            if (!isVendorUsagePage)
            {
                return false;
            }

            foreach (var r in descriptor.OutputReports)
            {
                int len = r.Length > 0 ? r.Length : maxOut;
                if (len > _config.CommandBytes.Length)
                {
                    var entry = ((byte)r.ReportID, len);
                    if (!outputReports.Contains(entry))
                    {
                        outputReports.Add(entry);
                    }
                }
            }

            if (outputReports.Count == 0)
            {
                outputReports.Add((0x00, maxOut));
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TryQueryEndpoint(
        EndpointCandidate candidate,
        out ParsedBatteryPacket parsed,
        out string? rawHex,
        out string? diagnostics)
    {
        parsed = default!;
        rawHex = null;
        diagnostics = null;

        if (!candidate.Device.TryOpen(out HidStream stream))
        {
            diagnostics = $"Could not open HID interface PID 0x{candidate.Device.ProductID:X4}.";
            return false;
        }

        using (stream)
        {
            stream.ReadTimeout = _config.TimeoutMs;
            stream.WriteTimeout = _config.TimeoutMs;

            List<(byte ReportId, int Length)> reportAttempts = _config.ForceReportId.HasValue
                ? new List<(byte ReportId, int Length)> { (_config.ForceReportId.Value, candidate.MaxOut) }
                : candidate.OutputReports;

            foreach (var (reportId, reportLen) in reportAttempts)
            {
                if (reportLen <= _config.CommandBytes.Length)
                {
                    continue;
                }

                try
                {
                    byte[] tx = AsusHidProtocolParser.BuildBatteryQuery(reportId, reportLen, _config);
                    stream.Write(tx, 0, tx.Length);

                    // Read up to 3 input packets in case a stale packet was sitting in the HID ring buffer.
                    byte[] rx = new byte[candidate.MaxIn];
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        int read = stream.Read(rx, 0, rx.Length);
                        if (read <= 0)
                        {
                            break;
                        }

                        var slice = rx.AsSpan(0, read);
                        if (AsusHidProtocolParser.TryParseBatteryResponse(slice, _config, candidate.ConnectionMode, out parsed))
                        {
                            rawHex = AsusHidProtocolParser.FormatHex(slice);
                            diagnostics =
                                $"PID 0x{candidate.Device.ProductID:X4} RID 0x{reportId:X2}: " +
                                $"{(parsed.LooksAsleep ? "Sleeping" : $"{parsed.Percent}% (Charging={parsed.IsCharging})")}";
                            return true;
                        }
                    }
                }
                catch (TimeoutException)
                {
                    diagnostics = $"Timeout querying PID 0x{candidate.Device.ProductID:X4} RID 0x{reportId:X2}.";
                }
                catch (Exception ex)
                {
                    diagnostics = $"HID error on PID 0x{candidate.Device.ProductID:X4}: {ex.Message}";
                }
            }
        }

        return false;
    }

    private static T SafeCall<T>(Func<T> action, T fallback)
    {
        try
        {
            return action();
        }
        catch
        {
            return fallback;
        }
    }

    private sealed record EndpointCandidate(
        HidDevice Device,
        MouseConnectionMode ConnectionMode,
        int MaxIn,
        int MaxOut,
        List<(byte ReportId, int Length)> OutputReports);
}
