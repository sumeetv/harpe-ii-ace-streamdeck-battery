using System.Globalization;
using System.Text;
using HidSharp;
using HidSharp.Reports;

namespace HarpeBattery.Probe;

internal static class Program
{
    private const int AsusVendorId = 0x0B05;
    private const int Harpe2DonglePid = 0x1AD0;
    private const int Harpe2WiredPid = 0x1C69;
    private const int Harpe2BootloaderPid = 0x1C6A;

    // Standard ASUS ROG mouse read-only battery query command: [0x12, 0x07]
    private static readonly byte[] DefaultBatteryCommand = [0x12, 0x07];

    private static int Main(string[] args)
    {
        var options = ProbeOptions.Parse(args);
        if (options.ShowHelp)
        {
            PrintUsage();
            return 0;
        }

        Console.WriteLine("=== ASUS ROG Harpe II Ace — HID Battery Probe (Phase 1) ===");
        Console.WriteLine($"Looking for ASUS HID devices (VID 0x{AsusVendorId:X4})...");
        Console.WriteLine();

        if (options.WatchMode)
        {
            RunWatchLoop(options);
            return 0;
        }

        RunSinglePass(options);
        return 0;
    }

    private static void RunWatchLoop(ProbeOptions options)
    {
        Console.WriteLine($"Watch mode enabled (polling every {options.WatchIntervalSeconds}s). Press Ctrl+C to stop.");
        Console.WriteLine();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        while (!cts.IsCancellationRequested)
        {
            Console.WriteLine($"--- Poll @ {DateTime.Now:HH:mm:ss} ---");
            RunSinglePass(options, compact: true);

            try
            {
                Task.Delay(TimeSpan.FromSeconds(options.WatchIntervalSeconds), cts.Token).Wait();
            }
            catch (AggregateException ex) when (ex.InnerException is TaskCanceledException)
            {
                break;
            }
        }
    }

    private static void RunSinglePass(ProbeOptions options, bool compact = false)
    {
        var allAsusDevices = DeviceList.Local
            .GetHidDevices(AsusVendorId)
            .OrderBy(d => d.ProductID)
            .ThenBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (allAsusDevices.Count == 0)
        {
            Console.WriteLine("No ASUS HID devices (VID 0x0B05) were found.");
            Console.WriteLine("Ensure your ROG SpeedNova 8K dongle or USB-C cable is connected.");
            return;
        }

        var filteredDevices = options.AllAsusPids
            ? allAsusDevices
            : allAsusDevices.Where(d => d.ProductID is Harpe2DonglePid or Harpe2WiredPid).ToList();

        if (filteredDevices.Count == 0)
        {
            Console.WriteLine(
                $"No Harpe II Ace PIDs (0x{Harpe2DonglePid:X4} dongle / 0x{Harpe2WiredPid:X4} wired) found, " +
                $"but {allAsusDevices.Count} other ASUS HID interface(s) were detected:");
            PrintDeviceListSummary(allAsusDevices);
            Console.WriteLine();
            Console.WriteLine("Tip: Re-run with --all-asus to inspect and probe all VID 0x0B05 interfaces.");
            return;
        }

        if (!compact)
        {
            Console.WriteLine($"Found {filteredDevices.Count} matching HID interface(s):");
            Console.WriteLine();
        }

        var candidateEndpoints = new List<CandidateEndpoint>();

        foreach (var device in filteredDevices)
        {
            if (device.ProductID == Harpe2BootloaderPid)
            {
                continue;
            }

            var endpoint = InspectDevice(device, printDetails: !compact);
            if (endpoint.IsVendorCandidate)
            {
                candidateEndpoints.Add(endpoint);
            }
        }

        if (options.ListOnly)
        {
            return;
        }

        if (candidateEndpoints.Count == 0)
        {
            Console.WriteLine("No vendor-defined HID interfaces (UsagePage >= 0xFF00 with I/O reports) were found.");
            Console.WriteLine("Try re-running with --all-asus to see every ASUS HID interface.");
            return;
        }

        if (!compact)
        {
            Console.WriteLine($"Probing {candidateEndpoints.Count} vendor-defined candidate interface(s)...");
            Console.WriteLine($"Command bytes: {FormatHex(options.CommandBytes)}");
            Console.WriteLine();
        }

        foreach (var candidate in candidateEndpoints)
        {
            ProbeEndpoint(candidate, options);
        }
    }

    private static void PrintDeviceListSummary(List<HidDevice> devices)
    {
        foreach (var group in devices.GroupBy(d => d.ProductID))
        {
            var sample = group.First();
            Console.WriteLine(
                $"  - VID:0x{sample.VendorID:X4} PID:0x{group.Key:X4} " +
                $"({DescribePid(group.Key)}) | Name: \"{SafeGetProductName(sample)}\" | Interfaces: {group.Count()}");
        }
    }

    private static CandidateEndpoint InspectDevice(HidDevice device, bool printDetails)
    {
        int maxIn = SafeCall(device.GetMaxInputReportLength, -1);
        int maxOut = SafeCall(device.GetMaxOutputReportLength, -1);
        int maxFeat = SafeCall(device.GetMaxFeatureReportLength, -1);

        var usagePairs = new List<(ushort Page, ushort Id)>();
        var outputReports = new List<(byte ReportId, int Length)>();
        var inputReports = new List<(byte ReportId, int Length)>();
        var featureReports = new List<(byte ReportId, int Length)>();
        bool descriptorParsed = false;
        string? descriptorError = null;

        try
        {
            ReportDescriptor descriptor = device.GetReportDescriptor();
            descriptorParsed = true;

            foreach (var item in descriptor.DeviceItems)
            {
                foreach (uint usage in item.Usages.GetAllValues())
                {
                    ushort page = (ushort)(usage >> 16);
                    ushort id = (ushort)(usage & 0xFFFF);
                    if (!usagePairs.Contains((page, id)))
                    {
                        usagePairs.Add((page, id));
                    }
                }
            }

            foreach (var r in descriptor.InputReports)
            {
                inputReports.Add(((byte)r.ReportID, r.Length));
            }

            foreach (var r in descriptor.OutputReports)
            {
                outputReports.Add(((byte)r.ReportID, r.Length));
            }

            foreach (var r in descriptor.FeatureReports)
            {
                featureReports.Add(((byte)r.ReportID, r.Length));
            }
        }
        catch (Exception ex)
        {
            descriptorError = ex.Message;
        }

        bool isVendorPage = usagePairs.Any(u => u.Page >= 0xFF00);
        bool hasIoReports = maxIn > 0 && maxOut > 0;
        bool isVendorCandidate = isVendorPage && hasIoReports;

        if (printDetails)
        {
            Console.WriteLine(
                $"[VID:0x{device.VendorID:X4} PID:0x{device.ProductID:X4} — {DescribePid(device.ProductID)}] " +
                $"\"{SafeGetProductName(device)}\"");
            Console.WriteLine($"  Path:     {device.DevicePath}");
            Console.WriteLine($"  Lengths:  In={maxIn}, Out={maxOut}, Feature={maxFeat}");

            if (descriptorParsed)
            {
                string usagesText = usagePairs.Count == 0
                    ? "(none)"
                    : string.Join(", ", usagePairs.Select(u => $"Page=0x{u.Page:X4} Usage=0x{u.Id:X4}"));
                Console.WriteLine($"  Usages:   {usagesText}");
                Console.WriteLine($"  InRpts:   {FormatReportList(inputReports)}");
                Console.WriteLine($"  OutRpts:  {FormatReportList(outputReports)}");
                Console.WriteLine($"  FeatRpts: {FormatReportList(featureReports)}");
                Console.WriteLine($"  Candidate:{(isVendorCandidate ? " YES (vendor-defined I/O)" : " no")}");
            }
            else
            {
                Console.WriteLine($"  Descriptor error: {descriptorError}");
            }

            Console.WriteLine();
        }

        return new CandidateEndpoint(
            device,
            maxIn,
            maxOut,
            maxFeat,
            usagePairs,
            outputReports,
            featureReports,
            isVendorCandidate);
    }

    private static void ProbeEndpoint(CandidateEndpoint endpoint, ProbeOptions options)
    {
        var dev = endpoint.Device;
        string header = $"[PID 0x{dev.ProductID:X4} {DescribePid(dev.ProductID)} | " +
                        $"Usage {FormatUsages(endpoint.Usages)} | Out={endpoint.MaxOut} In={endpoint.MaxIn}]";

        if (!dev.TryOpen(out HidStream stream))
        {
            Console.WriteLine($"{header} -> Could not open HID stream (access denied or locked).");
            return;
        }

        using (stream)
        {
            stream.ReadTimeout = options.TimeoutMs;
            stream.WriteTimeout = options.TimeoutMs;

            // Determine Output Report IDs to try (prefer descriptor-declared IDs; fall back to 0x00)
            List<(byte ReportId, int Length)> reportIdsToTry = endpoint.OutputReports.Count > 0
                ? endpoint.OutputReports
                    .Select(r => (r.ReportId, Length: r.Length > 0 ? r.Length : endpoint.MaxOut))
                    .Distinct()
                    .ToList()
                : new List<(byte ReportId, int Length)> { (0x00, endpoint.MaxOut) };

            if (options.ForceReportId.HasValue)
            {
                reportIdsToTry = new List<(byte ReportId, int Length)> { (options.ForceReportId.Value, endpoint.MaxOut) };
            }

            foreach (var (reportId, reportLen) in reportIdsToTry)
            {
                if (reportLen <= options.CommandBytes.Length)
                {
                    Console.WriteLine($"{header} ReportID=0x{reportId:X2} skipped (report length {reportLen} too small).");
                    continue;
                }

                byte[] tx = new byte[reportLen];
                tx[0] = reportId;
                Array.Copy(options.CommandBytes, 0, tx, 1, options.CommandBytes.Length);

                try
                {
                    stream.Write(tx, 0, tx.Length);

                    byte[] rx = new byte[endpoint.MaxIn];
                    int bytesRead = stream.Read(rx, 0, rx.Length);

                    Console.WriteLine($"{header} ReportID=0x{reportId:X2} -> READ {bytesRead} bytes:");
                    Console.WriteLine($"  TX (first 16B): {FormatHex(tx, Math.Min(16, tx.Length))}");
                    Console.WriteLine($"  RX (first 24B): {FormatHex(rx, Math.Min(24, bytesRead))}");
                    PrintInterestingBytes(rx, bytesRead);
                }
                catch (TimeoutException)
                {
                    Console.WriteLine($"{header} ReportID=0x{reportId:X2} -> Timeout after {options.TimeoutMs}ms (mouse asleep or wrong endpoint/report ID).");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"{header} ReportID=0x{reportId:X2} -> Error: {ex.GetType().Name}: {ex.Message}");
                }
            }

            if (options.TryFeatureReports && endpoint.MaxFeat > options.CommandBytes.Length)
            {
                List<(byte ReportId, int Length)> featIds = endpoint.FeatureReports.Count > 0
                    ? endpoint.FeatureReports
                        .Select(r => (r.ReportId, Length: r.Length > 0 ? r.Length : endpoint.MaxFeat))
                        .Distinct()
                        .ToList()
                    : new List<(byte ReportId, int Length)> { (0x00, endpoint.MaxFeat) };

                foreach (var (reportId, featLen) in featIds)
                {
                    try
                    {
                        byte[] featTx = new byte[featLen];
                        featTx[0] = reportId;
                        Array.Copy(options.CommandBytes, 0, featTx, 1, options.CommandBytes.Length);
                        stream.SetFeature(featTx);

                        byte[] featRx = new byte[featLen];
                        featRx[0] = reportId;
                        stream.GetFeature(featRx);

                        Console.WriteLine($"{header} FEATURE ReportID=0x{reportId:X2}:");
                        Console.WriteLine($"  RX (first 24B): {FormatHex(featRx, Math.Min(24, featRx.Length))}");
                        PrintInterestingBytes(featRx, featRx.Length);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"{header} FEATURE ReportID=0x{reportId:X2} -> Error: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
        }
    }

    private static void PrintInterestingBytes(byte[] buffer, int length)
    {
        var nonZero = new List<string>();
        var pctCandidates = new List<string>();

        int inspectLen = Math.Min(length, 24);
        for (int i = 0; i < inspectLen; i++)
        {
            byte b = buffer[i];
            if (b != 0)
            {
                nonZero.Add($"[{i}]=0x{b:X2}({b})");
            }

            if (i >= 3 && b is >= 1 and <= 100)
            {
                pctCandidates.Add($"[{i}]={b}%");
            }
        }

        Console.WriteLine($"  Non-zero:       {(nonZero.Count > 0 ? string.Join(", ", nonZero) : "(all zeros)")}");
        if (pctCandidates.Count > 0)
        {
            Console.WriteLine($"  Possible %:     {string.Join(", ", pctCandidates)}");
        }
    }

    private static string DescribePid(int pid) => pid switch
    {
        Harpe2DonglePid => "Harpe II Ace 2.4GHz SpeedNova 8K Dongle",
        Harpe2WiredPid => "Harpe II Ace Wired USB-C",
        Harpe2BootloaderPid => "Harpe II Ace Bootloader/DFU",
        0x1ACE => "ASUS ROG Omni Receiver",
        _ => "Other ASUS Device"
    };

    private static string SafeGetProductName(HidDevice device)
    {
        try
        {
            return device.GetProductName();
        }
        catch
        {
            try
            {
                return device.GetFriendlyName();
            }
            catch
            {
                return "(unknown)";
            }
        }
    }

    private static T SafeCall<T>(Func<T> func, T fallback)
    {
        try
        {
            return func();
        }
        catch
        {
            return fallback;
        }
    }

    private static string FormatReportList(List<(byte ReportId, int Length)> reports)
    {
        if (reports.Count == 0)
        {
            return "(none)";
        }

        return string.Join(", ", reports.Select(r => $"ID=0x{r.ReportId:X2}({r.Length}B)"));
    }

    private static string FormatUsages(List<(ushort Page, ushort Id)> usages)
    {
        if (usages.Count == 0)
        {
            return "none";
        }

        return string.Join(",", usages.Select(u => $"0x{u.Page:X4}:0x{u.Id:X4}"));
    }

    private static string FormatHex(byte[] data, int? count = null)
    {
        int len = count ?? data.Length;
        var sb = new StringBuilder(len * 3);
        for (int i = 0; i < len; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[i].ToString("X2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            HarpeBattery.Probe — Phase 1 HID Discovery & Battery Protocol Verification

            Usage:
              dotnet run --project src/HarpeBattery.Probe -- [options]

            Options:
              --list-only          Enumerate HID interfaces & descriptors without sending any reports
              --all-asus           Include all VID 0x0B05 devices (not just PIDs 0x1AD0 / 0x1C69)
              --watch [seconds]    Continuously poll every N seconds (default: 5s)
              --raw <hex>          Send custom hex payload bytes after ReportID (default: "12 07")
              --report-id <hex>    Force a specific Report ID byte (e.g. --report-id 00)
              --feature            Also attempt SetFeature/GetFeature probe on feature reports
              --timeout <ms>       HID read/write timeout in milliseconds (default: 500)
              -h, --help           Show this help message
            """);
    }

    private sealed record CandidateEndpoint(
        HidDevice Device,
        int MaxIn,
        int MaxOut,
        int MaxFeat,
        List<(ushort Page, ushort Id)> Usages,
        List<(byte ReportId, int Length)> OutputReports,
        List<(byte ReportId, int Length)> FeatureReports,
        bool IsVendorCandidate);

    private sealed class ProbeOptions
    {
        public bool ShowHelp { get; private set; }
        public bool ListOnly { get; private set; }
        public bool AllAsusPids { get; private set; }
        public bool WatchMode { get; private set; }
        public int WatchIntervalSeconds { get; private set; } = 5;
        public bool TryFeatureReports { get; private set; }
        public int TimeoutMs { get; private set; } = 500;
        public byte? ForceReportId { get; private set; }
        public byte[] CommandBytes { get; private set; } = DefaultBatteryCommand;

        public static ProbeOptions Parse(string[] args)
        {
            var opts = new ProbeOptions();
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "-h":
                    case "--help":
                        opts.ShowHelp = true;
                        break;
                    case "--list-only":
                        opts.ListOnly = true;
                        break;
                    case "--all-asus":
                        opts.AllAsusPids = true;
                        break;
                    case "--feature":
                        opts.TryFeatureReports = true;
                        break;
                    case "--watch":
                        opts.WatchMode = true;
                        if (i + 1 < args.Length && int.TryParse(args[i + 1], out int secs) && secs > 0)
                        {
                            opts.WatchIntervalSeconds = secs;
                            i++;
                        }
                        break;
                    case "--timeout":
                        if (i + 1 < args.Length && int.TryParse(args[i + 1], out int ms) && ms > 0)
                        {
                            opts.TimeoutMs = ms;
                            i++;
                        }
                        break;
                    case "--report-id":
                        if (i + 1 < args.Length)
                        {
                            opts.ForceReportId = ParseHexByte(args[++i]);
                        }
                        break;
                    case "--raw":
                        if (i + 1 < args.Length)
                        {
                            opts.CommandBytes = ParseHexBytes(args[++i]);
                        }
                        break;
                }
            }

            return opts;
        }

        private static byte ParseHexByte(string input)
        {
            string cleaned = input.Replace("0x", "", StringComparison.OrdinalIgnoreCase).Trim();
            return byte.Parse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        private static byte[] ParseHexBytes(string input)
        {
            var parts = input
                .Split([' ', ',', '-', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length == 0)
            {
                return DefaultBatteryCommand;
            }

            return parts.Select(ParseHexByte).ToArray();
        }
    }
}
