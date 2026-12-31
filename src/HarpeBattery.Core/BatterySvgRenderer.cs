using System.Globalization;
using System.Text;

namespace HarpeBattery.Core;

/// <summary>
/// Generates crisp 144x144 SVG icons for Stream Deck LCD keys, encoded as Base64 SVG data URIs
/// (avoiding Stream Deck's URL-encoding issue with literal '%' symbols).
/// </summary>
public static class BatterySvgRenderer
{
    public static string RenderDataUri(BatterySnapshot snapshot, PluginSettings? settings = null)
    {
        string svg = RenderSvg(snapshot, settings);
        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
        return $"data:image/svg+xml;base64,{base64}";
    }

    public static string RenderSvg(BatterySnapshot snapshot, PluginSettings? settings = null)
    {
        var cfg = (settings ?? new PluginSettings()).Normalized();
        return cfg.DisplayStyle switch
        {
            PluginSettings.StyleBattery => RenderBatteryIconSvg(snapshot, cfg),
            PluginSettings.StyleMinimal => RenderMinimalSvg(snapshot, cfg),
            _ => RenderRingSvg(snapshot, cfg)
        };
    }

    private static string RenderRingSvg(BatterySnapshot snapshot, PluginSettings cfg)
    {
        int pct = Math.Clamp(snapshot.Percent ?? 0, 0, 100);
        string accent = GetAccentColor(snapshot, cfg.LowBatteryThreshold);
        string textColor = snapshot.State is MousePowerState.Sleeping or MousePowerState.Disconnected
            ? "#94A3B8"
            : "#F8FAFC";
        string borderStroke = IsLowWarning(snapshot, cfg.LowBatteryThreshold) ? "#EF4444" : "#1E293B";
        string borderWidth = IsLowWarning(snapshot, cfg.LowBatteryThreshold) ? "3" : "1.5";

        // Circle geometry: radius 44 around (72, 66)
        const double radius = 44.0;
        double circumference = 2.0 * Math.PI * radius;
        double progressFraction = snapshot.State == MousePowerState.Disconnected ? 0.0 : pct / 100.0;
        double filled = circumference * progressFraction;
        double remaining = Math.Max(0.0, circumference - filled);

        string dashArray = string.Format(
            CultureInfo.InvariantCulture,
            "{0:0.##} {1:0.##}",
            filled,
            remaining);

        string centerText = snapshot.Percent.HasValue && snapshot.State != MousePowerState.Disconnected
            ? $"{pct}%"
            : "--";

        string badgeText = GetModeBadgeText(snapshot);
        string topGlyph = GetStatusGlyphSvg(snapshot, accent, x: 72, y: 40);

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 144 144" width="144" height="144">
              <rect x="2" y="2" width="140" height="140" rx="22" fill="#0B1120" stroke="{borderStroke}" stroke-width="{borderWidth}"/>
              <circle cx="72" cy="64" r="44" fill="none" stroke="#1E293B" stroke-width="10"/>
              <circle cx="72" cy="64" r="44" fill="none" stroke="{accent}" stroke-width="10"
                      stroke-linecap="round" stroke-dasharray="{dashArray}"
                      transform="rotate(-90 72 64)"/>
              {topGlyph}
              <text x="72" y="75" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif"
                    font-size="28" font-weight="700" fill="{textColor}">{centerText}</text>
              <rect x="34" y="114" width="76" height="20" rx="10" fill="#162033"/>
              <text x="72" y="128" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif"
                    font-size="11" font-weight="700" letter-spacing="0.8" fill="{accent}">{badgeText}</text>
            </svg>
            """;
    }

    private static string RenderBatteryIconSvg(BatterySnapshot snapshot, PluginSettings cfg)
    {
        int pct = Math.Clamp(snapshot.Percent ?? 0, 0, 100);
        string accent = GetAccentColor(snapshot, cfg.LowBatteryThreshold);
        string textColor = snapshot.State is MousePowerState.Sleeping or MousePowerState.Disconnected
            ? "#94A3B8"
            : "#F8FAFC";
        string borderStroke = IsLowWarning(snapshot, cfg.LowBatteryThreshold) ? "#EF4444" : "#1E293B";
        string borderWidth = IsLowWarning(snapshot, cfg.LowBatteryThreshold) ? "3" : "1.5";

        double fillWidth = snapshot.State == MousePowerState.Disconnected ? 0 : Math.Round(86.0 * pct / 100.0, 1);
        string fillWidthStr = fillWidth.ToString("0.#", CultureInfo.InvariantCulture);

        string pctText = snapshot.Percent.HasValue && snapshot.State != MousePowerState.Disconnected
            ? $"{pct}%"
            : "--";

        string badgeText = GetModeBadgeText(snapshot);
        string boltOverlay = snapshot.State == MousePowerState.Charging
            ? """<polygon points="73,30 62,48 70,48 67,62 79,43 71,43" fill="#FFFFFF" stroke="#0B1120" stroke-width="1.5"/>"""
            : snapshot.State == MousePowerState.Sleeping
                ? """<text x="69" y="51" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif" font-size="14" font-weight="700" fill="#E2E8F0">ZZZ</text>"""
                : "";

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 144 144" width="144" height="144">
              <rect x="2" y="2" width="140" height="140" rx="22" fill="#0B1120" stroke="{borderStroke}" stroke-width="{borderWidth}"/>
              <rect x="20" y="24" width="96" height="44" rx="8" fill="#131D31" stroke="#475569" stroke-width="3"/>
              <rect x="118" y="37" width="8" height="18" rx="3" fill="#475569"/>
              <rect x="25" y="29" width="{fillWidthStr}" height="34" rx="5" fill="{accent}"/>
              {boltOverlay}
              <text x="72" y="102" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif"
                    font-size="30" font-weight="700" fill="{textColor}">{pctText}</text>
              <text x="72" y="125" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif"
                    font-size="12" font-weight="700" letter-spacing="0.8" fill="{accent}">{badgeText}</text>
            </svg>
            """;
    }

    private static string RenderMinimalSvg(BatterySnapshot snapshot, PluginSettings cfg)
    {
        int pct = Math.Clamp(snapshot.Percent ?? 0, 0, 100);
        string accent = GetAccentColor(snapshot, cfg.LowBatteryThreshold);
        string textColor = snapshot.State is MousePowerState.Sleeping or MousePowerState.Disconnected
            ? "#94A3B8"
            : "#FFFFFF";
        string borderStroke = IsLowWarning(snapshot, cfg.LowBatteryThreshold) ? "#EF4444" : "#1E293B";
        string borderWidth = IsLowWarning(snapshot, cfg.LowBatteryThreshold) ? "3" : "1.5";

        double barWidth = snapshot.State == MousePowerState.Disconnected ? 0 : Math.Round(104.0 * pct / 100.0, 1);
        string barWidthStr = barWidth.ToString("0.#", CultureInfo.InvariantCulture);

        string pctText = snapshot.Percent.HasValue && snapshot.State != MousePowerState.Disconnected
            ? $"{pct}%"
            : "--";

        string badgeText = GetModeBadgeText(snapshot);

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 144 144" width="144" height="144">
              <rect x="2" y="2" width="140" height="140" rx="22" fill="#0B1120" stroke="{borderStroke}" stroke-width="{borderWidth}"/>
              <text x="72" y="34" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif"
                    font-size="12" font-weight="700" letter-spacing="1.2" fill="#94A3B8">HARPE II</text>
              <text x="72" y="84" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif"
                    font-size="42" font-weight="800" fill="{textColor}">{pctText}</text>
              <rect x="20" y="98" width="104" height="10" rx="5" fill="#1E293B"/>
              <rect x="20" y="98" width="{barWidthStr}" height="10" rx="5" fill="{accent}"/>
              <text x="72" y="128" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif"
                    font-size="12" font-weight="700" letter-spacing="0.8" fill="{accent}">{badgeText}</text>
            </svg>
            """;
    }

    private static string GetAccentColor(BatterySnapshot snapshot, int lowThreshold)
    {
        return snapshot.State switch
        {
            MousePowerState.Charging => "#10B981",
            MousePowerState.Sleeping => "#64748B",
            MousePowerState.Disconnected => "#475569",
            _ => (snapshot.Percent ?? 0) <= lowThreshold
                ? "#EF4444"
                : (snapshot.Percent ?? 0) <= 40
                    ? "#F59E0B"
                    : "#22C55E"
        };
    }

    private static bool IsLowWarning(BatterySnapshot snapshot, int lowThreshold) =>
        snapshot.State == MousePowerState.Online &&
        snapshot.Percent.HasValue &&
        snapshot.Percent.Value <= lowThreshold;

    private static string GetModeBadgeText(BatterySnapshot snapshot) => snapshot.State switch
    {
        MousePowerState.Charging => "CHARGING",
        MousePowerState.Sleeping => "SLEEP",
        MousePowerState.Disconnected => "OFFLINE",
        _ => snapshot.ConnectionMode switch
        {
            MouseConnectionMode.WiredUsb => "USB",
            MouseConnectionMode.Wireless24G => "2.4G",
            _ => "HARPE II"
        }
    };

    private static string GetStatusGlyphSvg(BatterySnapshot snapshot, string accent, int x, int y)
    {
        return snapshot.State switch
        {
            MousePowerState.Charging =>
                $"""<polygon points="{x + 1},{y - 12} {x - 6},{y} {x},{y} {x - 2},{y + 10} {x + 6},{y - 2} {x},{y - 2}" fill="{accent}"/>""",
            MousePowerState.Sleeping =>
                $"""<text x="{x}" y="{y + 2}" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif" font-size="11" font-weight="700" fill="#94A3B8">ZZZ</text>""",
            _ => ""
        };
    }
}
