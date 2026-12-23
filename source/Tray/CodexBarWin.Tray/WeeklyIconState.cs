using System;
using System.Collections.Generic;
using System.Linq;
using CodexBarWin.Core.Models;

namespace CodexBarWin.Tray;

internal sealed record TrayBarEntry(string ProviderId, string DisplayName, string ShortName, double? Fraction, bool NeedsLogin);

internal sealed record WeeklyIconState(
    double? Codex,
    double? Claude,
    bool ClaudeNeedsLogin = false,
    double? Gemini = null,
    bool GeminiNeedsLogin = false,
    IReadOnlyList<TrayBarEntry>? Bars = null)
{
    public IReadOnlyList<TrayBarEntry> ActiveBars => Bars ?? DefaultBars();

    public static WeeklyIconState FromSnapshots(IReadOnlyList<UsageSnapshot> snapshots)
    {
        double? codex = FindWeekly(snapshots, "codex");
        double? claude = FindWeekly(snapshots, "claude");
        double? gemini = FindWeekly(snapshots, "gemini");
        bool claudeNeedsLogin = snapshots.Any(ClaudeRenewal.Applies);
        bool geminiNeedsLogin = snapshots.Any(GeminiRenewal.Applies);

        var bars = new List<TrayBarEntry>();
        foreach (UsageSnapshot snapshot in snapshots)
        {
            if (bars.Any(b => b.ProviderId == snapshot.ProviderId)) continue;
            switch (snapshot.ProviderId)
            {
                case "codex":
                    bars.Add(new TrayBarEntry("codex", "Codex", "Cdx", codex, false));
                    break;
                case "claude":
                    bars.Add(new TrayBarEntry("claude", "Claude", "Cld", claude, claudeNeedsLogin));
                    break;
                case "gemini":
                    bars.Add(new TrayBarEntry("gemini", "Gemini", "Gem", gemini, geminiNeedsLogin));
                    break;
            }
        }
        return new WeeklyIconState(codex, claude, claudeNeedsLogin, gemini, geminiNeedsLogin,
            bars.Count > 0 ? bars : null);
    }

    private IReadOnlyList<TrayBarEntry> DefaultBars() => new[]
    {
        new TrayBarEntry("codex", "Codex", "Cdx", Codex, false),
        new TrayBarEntry("claude", "Claude", "Cld", Claude, ClaudeNeedsLogin)
    };

    private static double? FindWeekly(IReadOnlyList<UsageSnapshot> snapshots, string provider)
    {
        var meter = snapshots.FirstOrDefault(s => s.ProviderId == provider && s.Status == ProviderStatus.Ok)
            ?.Meters.FirstOrDefault(m => m.Label.StartsWith("Weekly", StringComparison.OrdinalIgnoreCase));
        return meter != null && meter.Limit > 0 && double.IsFinite(meter.Fraction)
            ? Math.Clamp(meter.Fraction, 0, 1) : null;
    }

    public string Tooltip => FormatTooltip();

    public string FormatTooltip(string prefix = "", string suffix = "")
    {
        IReadOnlyList<TrayBarEntry> bars = ActiveBars;
        string full = prefix + string.Join(" · ", bars.Select(b => $"{b.DisplayName} {FormatValue(b, compact: false)}")) + suffix;
        if (full.Length <= 63) return full;

        string compactValues = prefix + string.Join(" · ", bars.Select(b => $"{b.DisplayName} {FormatValue(b, compact: true)}")) + suffix;
        if (compactValues.Length <= 63) return compactValues;

        string compactAll = prefix + string.Join(" · ", bars.Select(b => $"{b.ShortName} {FormatValue(b, compact: true)}")) + suffix;
        return compactAll.Length <= 63 ? compactAll : compactAll[..63];
    }

    private static string FormatValue(TrayBarEntry bar, bool compact)
    {
        if (bar.NeedsLogin) return compact ? "login" : "login needed";
        return bar.Fraction.HasValue ? $"{bar.Fraction.Value:P0}" : (compact ? "n/a" : "unavailable");
    }
}
