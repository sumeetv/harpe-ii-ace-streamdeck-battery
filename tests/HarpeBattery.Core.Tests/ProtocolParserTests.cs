using HarpeBattery.Core;
using Xunit;

namespace HarpeBattery.Core.Tests;

public class ProtocolParserTests
{
    [Fact]
    public void BuildBatteryQuery_CreatesZeroPaddedFrameWithReportIdAndCommand()
    {
        var cfg = new ProtocolConfig();
        byte[] frame = AsusHidProtocolParser.BuildBatteryQuery(0x03, 65, cfg);

        Assert.Equal(65, frame.Length);
        Assert.Equal(0x03, frame[0]);
        Assert.Equal(0x12, frame[1]);
        Assert.Equal(0x07, frame[2]);
        Assert.All(frame.Skip(3), b => Assert.Equal(0x00, b));
    }

    [Fact]
    public void TryParseBatteryResponse_ParsesStandardWirelessPercent()
    {
        var cfg = new ProtocolConfig();
        byte[] rx = new byte[65];
        rx[0] = 0x00;
        rx[1] = 0x12;
        rx[2] = 0x07;
        rx[5] = 84;
        rx[10] = 0x00;

        bool ok = AsusHidProtocolParser.TryParseBatteryResponse(rx, cfg, MouseConnectionMode.Wireless24G, out var parsed);

        Assert.True(ok);
        Assert.Equal(84, parsed.Percent);
        Assert.False(parsed.IsCharging);
        Assert.False(parsed.LooksAsleep);
    }

    [Fact]
    public void TryParseBatteryResponse_ParsesShiftedReceiverEchoAndChargingFlag()
    {
        var cfg = new ProtocolConfig();
        byte[] rx = new byte[65];
        rx[0] = 0x03; // Report ID
        rx[1] = 0x01; // Receiver channel prefix
        rx[2] = 0x12;
        rx[3] = 0x07;
        rx[6] = 62;   // Battery index 5 + shift 1
        rx[11] = 0x01; // Charging index 10 + shift 1

        bool ok = AsusHidProtocolParser.TryParseBatteryResponse(rx, cfg, MouseConnectionMode.Wireless24G, out var parsed);

        Assert.True(ok);
        Assert.Equal(62, parsed.Percent);
        Assert.True(parsed.IsCharging);
        Assert.False(parsed.LooksAsleep);
    }

    [Fact]
    public void TryParseBatteryResponse_DetectsWirelessSleepWhenZeroAndNotCharging()
    {
        var cfg = new ProtocolConfig();
        byte[] rx = new byte[65];
        rx[1] = 0x12;
        rx[2] = 0x07;
        rx[5] = 0;
        rx[10] = 0;

        bool ok = AsusHidProtocolParser.TryParseBatteryResponse(rx, cfg, MouseConnectionMode.Wireless24G, out var parsed);

        Assert.True(ok);
        Assert.True(parsed.LooksAsleep);
    }

    [Fact]
    public void TryParseBatteryResponse_RejectsUnrelatedHidPacket()
    {
        var cfg = new ProtocolConfig();
        byte[] rx = new byte[65];
        rx[1] = 0x51;
        rx[2] = 0x99;
        rx[5] = 50;

        bool ok = AsusHidProtocolParser.TryParseBatteryResponse(rx, cfg, MouseConnectionMode.Wireless24G, out _);

        Assert.False(ok);
    }

    [Fact]
    public void TryParseBatteryResponse_WiredUsbUnder100MarksCharging()
    {
        var cfg = new ProtocolConfig();
        byte[] rx = new byte[65];
        rx[1] = 0x12;
        rx[2] = 0x07;
        rx[5] = 75;
        rx[10] = 0;

        bool ok = AsusHidProtocolParser.TryParseBatteryResponse(rx, cfg, MouseConnectionMode.WiredUsb, out var parsed);

        Assert.True(ok);
        Assert.Equal(75, parsed.Percent);
        Assert.True(parsed.IsCharging);
    }
}
