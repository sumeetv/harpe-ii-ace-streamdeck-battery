using System.Text;
using System.Xml.Linq;
using HarpeBattery.Core;
using Xunit;

namespace HarpeBattery.Core.Tests;

public class SvgRendererTests
{
    [Theory]
    [InlineData(PluginSettings.StyleRing, 85, MouseConnectionMode.Wireless24G, MousePowerState.Online, "85%", "2.4G")]
    [InlineData(PluginSettings.StyleRing, 42, MouseConnectionMode.WiredUsb, MousePowerState.Charging, "42%", "CHARGING")]
    [InlineData(PluginSettings.StyleRing, 67, MouseConnectionMode.Wireless24G, MousePowerState.Sleeping, "67%", "SLEEP")]
    [InlineData(PluginSettings.StyleRing, null, MouseConnectionMode.None, MousePowerState.Disconnected, "--", "OFFLINE")]
    [InlineData(PluginSettings.StyleBattery, 15, MouseConnectionMode.Wireless24G, MousePowerState.Online, "15%", "2.4G")]
    [InlineData(PluginSettings.StyleMinimal, 99, MouseConnectionMode.WiredUsb, MousePowerState.Online, "99%", "USB")]
    public void RenderDataUri_ProducesValidBase64SvgXmlForAllStylesAndStates(
        string style,
        int? percent,
        MouseConnectionMode mode,
        MousePowerState state,
        string expectedPercentText,
        string expectedBadgeText)
    {
        var snapshot = new BatterySnapshot(percent, state == MousePowerState.Charging, mode, state, DateTimeOffset.UtcNow);
        var settings = new PluginSettings { DisplayStyle = style, LowBatteryThreshold = 20 };

        string dataUri = BatterySvgRenderer.RenderDataUri(snapshot, settings);

        Assert.StartsWith("data:image/svg+xml;base64,", dataUri);
        string base64 = dataUri["data:image/svg+xml;base64,".Length..];
        string decodedSvg = Encoding.UTF8.GetString(Convert.FromBase64String(base64));

        // Ensure SVG is well-formed XML
        var doc = XDocument.Parse(decodedSvg);
        Assert.Equal("svg", doc.Root?.Name.LocalName);
        Assert.Contains(expectedPercentText, decodedSvg);
        Assert.Contains(expectedBadgeText, decodedSvg);
    }

    [Fact]
    public void RenderSvg_LowBatteryUsesRedAlertBorder()
    {
        var snapshot = new BatterySnapshot(15, false, MouseConnectionMode.Wireless24G, MousePowerState.Online, DateTimeOffset.UtcNow);
        var settings = new PluginSettings { LowBatteryThreshold = 20, DisplayStyle = PluginSettings.StyleRing };

        string svg = BatterySvgRenderer.RenderSvg(snapshot, settings);

        Assert.Contains("stroke=\"#EF4444\"", svg);
    }
}
