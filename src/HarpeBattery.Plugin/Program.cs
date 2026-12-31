using HarpeBattery.Core;

namespace HarpeBattery.Plugin;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HarpeBatteryPlugin");
        var logger = new FileLogger(logDir);

        logger.Log($"=== HarpeBatteryPlugin starting (PID {Environment.ProcessId}) ===");

        if (!TryParseStreamDeckArgs(args, out int port, out string pluginUuid, out string registerEvent))
        {
            logger.Log("Missing Stream Deck launch arguments (-port, -pluginUUID, -registerEvent). Exiting.");
            return 1;
        }

        // Allow optional protocol.json override either in %LOCALAPPDATA%\HarpeBatteryPlugin\protocol.json
        // or next to the plugin executable.
        string localOverridePath = Path.Combine(logDir, "protocol.json");
        string binOverridePath = Path.Combine(AppContext.BaseDirectory, "protocol.json");
        string? activeOverridePath = File.Exists(localOverridePath)
            ? localOverridePath
            : File.Exists(binOverridePath)
                ? binOverridePath
                : null;

        var protocolConfig = ProtocolConfig.LoadOrDefault(activeOverridePath, logger.Log);
        var reader = new AsusHidBatteryReader(protocolConfig, logger.Log);
        using var monitor = new BatteryMonitorService(reader, TimeSpan.FromMinutes(5), logger.Log);
        using var shutdownCts = new CancellationTokenSource();

        using var sysEvents = new WindowsSystemEventMonitor(
            onSuspend: monitor.Suspend,
            onResume: () => _ = monitor.ResumeAsync(cancellationToken: shutdownCts.Token),
            onUsbChanged: () => _ = monitor.RequestRefreshAsync("usb-device-change", shutdownCts.Token),
            log: logger.Log);

        using var client = new StreamDeckClient(port, pluginUuid, registerEvent, monitor, logger.Log);

        monitor.Start();

        try
        {
            await client.RunAsync(shutdownCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            logger.Log($"Fatal plugin error: {ex}");
            return 1;
        }
        finally
        {
            shutdownCts.Cancel();
            logger.Log("=== HarpeBatteryPlugin exiting cleanly ===");
        }

        return 0;
    }

    private static bool TryParseStreamDeckArgs(
        string[] args,
        out int port,
        out string pluginUuid,
        out string registerEvent)
    {
        port = 0;
        pluginUuid = string.Empty;
        registerEvent = string.Empty;

        for (int i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "-port":
                    int.TryParse(args[++i], out port);
                    break;
                case "-pluginUUID":
                    pluginUuid = args[++i];
                    break;
                case "-registerEvent":
                    registerEvent = args[++i];
                    break;
                case "-info":
                    i++;
                    break;
            }
        }

        return port > 0 && !string.IsNullOrWhiteSpace(pluginUuid) && !string.IsNullOrWhiteSpace(registerEvent);
    }
}
