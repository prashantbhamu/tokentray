using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using CodexBarWin.Core;
using CodexBarWin.Core.Models;
using CodexBarWin.Core.Providers;
using CodexBarWin.Tray;

internal static class GeminiProviderTests
{
    public static void Run(string output, Action<bool, string> check)
    {
        string root = Path.GetFullPath(Path.Combine(output, "gemini-fixtures-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);

        RunParserTests(check);
        RunLocatorTests(root, check);
        RunProviderAndCacheTests(check);
        RunCliClientTests(root, check);
        RunParallelRegistryTests(check);
        RunDynamicTrayAndTooltipTests(output, check);
    }

    private static void RunParserTests(Action<bool, string> check)
    {
        string liveShape = JsonSerializer.Serialize(new
        {
            conversation_id = "",
            status = "SUCCESS",
            response = "Gemini Models\tWeekly Limit Remaining\t88%\t2026-12-30T04:40:37Z\nGemini Models\tFive Hour Limit Remaining\t51%\t2026-12-23T10:50:29Z\n",
            command = new
            {
                name = "usage",
                data = new
                {
                    groups = new object[]
                    {
                        new
                        {
                            name = "Gemini Models",
                            buckets = new object[]
                            {
                                new { id = "gemini-weekly", name = "Weekly Limit Remaining", window = "weekly", remaining_fraction = 0.8773553371429443, reset_time = "2026-12-30T04:40:37Z" },
                                new { id = "gemini-5h", name = "Five Hour Limit Remaining", window = "5h", remaining_fraction = 0.5094212293624878, reset_time = "2026-12-23T10:50:29Z" }
                            }
                        },
                        new
                        {
                            name = "Claude and GPT models",
                            buckets = new object[]
                            {
                                new { id = "3p-weekly", name = "Weekly Limit Remaining", window = "weekly", remaining_fraction = 0.1 },
                                new { id = "3p-5h", name = "Five Hour Limit Remaining", window = "5h", remaining_fraction = 0.2 }
                            }
                        }
                    }
                }
            }
        });

        AgyUsageResponse? parsed = AgyUsageParser.Parse(liveShape);
        check(parsed != null && parsed.HasGeminiGroup, "Live agy usage JSON parses cleanly");
        check(Math.Abs((parsed!.FiveHour?.RemainingFraction ?? -1) - 0.5094212293624878) < 1e-6, "5-hour bucket comes from Gemini group, not 3p group");
        check(Math.Abs((parsed.Weekly?.RemainingFraction ?? -1) - 0.8773553371429443) < 1e-6, "Weekly bucket comes from Gemini group, not 3p group");
        check(parsed.FiveHour?.ResetsAt == DateTimeOffset.Parse("2026-12-23T10:50:29Z"), "5-hour reset time parses as UTC ISO timestamp");
        check(parsed.Weekly?.ResetsAt == DateTimeOffset.Parse("2026-12-30T04:40:37Z"), "Weekly reset time parses as UTC ISO timestamp");

        // Missing remaining_fraction (omitted by agy when absent) must stay null, never 0.
        string missingRemaining = "{\"status\":\"SUCCESS\",\"command\":{\"data\":{\"groups\":[{\"name\":\"Gemini Models\",\"buckets\":[{\"id\":\"gemini-weekly\",\"window\":\"weekly\"}]}]}}}";
        AgyUsageResponse? missing = AgyUsageParser.Parse(missingRemaining);
        check(missing != null && missing.HasGeminiGroup && missing.Weekly?.RemainingFraction == null, "Omitted remaining_fraction stays null instead of fabricating 0");

        // Only 3p models present must not masquerade as Gemini.
        string only3p = "{\"status\":\"SUCCESS\",\"command\":{\"data\":{\"groups\":[{\"name\":\"Claude and GPT models\",\"buckets\":[{\"id\":\"3p-weekly\",\"window\":\"weekly\",\"remaining_fraction\":0.5}]}]}}}";
        AgyUsageResponse? nonGemini = AgyUsageParser.Parse(only3p);
        check(nonGemini != null && !nonGemini.HasGeminiGroup && nonGemini.Weekly == null && nonGemini.FiveHour == null, "Non-Gemini model groups are ignored");

        // Malformed / non-success payloads fail safely without throwing.
        foreach (string bad in new[] { "", "[]", "null", "42", "not json", "{\"status\":\"ERROR\",\"error\":\"not logged in\"}" })
        {
            check(AgyUsageParser.Parse(bad) == null, $"Invalid or error agy payload is rejected safely: {bad}");
        }
        check(AgyUsageParser.LooksLikeAuthError("Error: not signed in, please authenticate"), "Auth errors are detected");
        check(AgyUsageParser.LooksLikeRateLimit("HTTP 429 Too Many Requests"), "Rate limit errors are detected");
        check(AgyUsageParser.LooksLikeNetworkError("dial tcp: no such host"), "Network errors are detected");
    }

    private static void RunLocatorTests(string root, Action<bool, string> check)
    {
        string bin = Path.Combine(root, "agy bin");
        string localAppData = Path.Combine(root, "localappdata");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(localAppData);

        check(AgyCliLocator.FindCli("", localAppData) == null, "Missing agy CLI returns null");
        string fakeCmd = Path.Combine(bin, "agy.cmd");
        File.WriteAllText(fakeCmd, "@echo off\r\n");
        check(AgyCliLocator.FindCli($"\"{bin}\"{Path.PathSeparator}C:\\nowhere", localAppData) == fakeCmd, "agy CLI found on PATH including quoted spaces");
        check(AgyCliLocator.FindCli("agy bin", localAppData) == null, "Relative PATH entries are never trusted for agy");

        string nativeBin = Path.Combine(localAppData, "agy", "bin");
        Directory.CreateDirectory(nativeBin);
        string nativeExe = Path.Combine(nativeBin, "agy.exe");
        File.WriteAllText(nativeExe, "fake");
        check(AgyCliLocator.FindCli("C:\\nowhere", localAppData) == nativeExe, "Official Windows default %LOCALAPPDATA%\\agy\\bin\\agy.exe is used as fallback");
    }

    private static void RunProviderAndCacheTests(Action<bool, string> check)
    {
        var fake = new FakeAgyClient();
        var missing = new GeminiProvider(fake, () => null).Refresh();
        check(missing.Status == ProviderStatus.NotInstalled && !missing.LoginRenewable && fake.Calls == 0, "Missing agy reports NotInstalled without calling client");

        var noNet = new GeminiProvider(null, () => "C:\\fake\\agy.exe").Refresh();
        check(noNet.Status == ProviderStatus.NoData && !noNet.LoginRenewable, "Network-off Gemini reports NoData cleanly");

        DateTimeOffset fiveReset = DateTimeOffset.UtcNow.AddHours(2);
        DateTimeOffset weekReset = DateTimeOffset.UtcNow.AddDays(5);
        fake.Next = new AgyUsageResponse(
            new AgyQuotaBucket("gemini-5h", "Five Hour Limit Remaining", "5h", 0.51, fiveReset),
            new AgyQuotaBucket("gemini-weekly", "Weekly Limit Remaining", "weekly", 0.88, weekReset),
            "Pro",
            "user-a@example.com",
            HasGeminiGroup: true);
        var provider = new GeminiProvider(fake, () => "C:\\fake\\agy.exe");
        UsageSnapshot live = provider.Refresh();
        check(live.Status == ProviderStatus.Ok && live.Source == UsageDataSource.Live && live.DisplayName == "Gemini", "Live Gemini snapshot succeeds");
        check(live.Meters.Count == 2 && live.Meters[0].Label == "Session (5h)" && live.Meters[1].Label == "Weekly", "Session (5h) precedes Weekly");
        check(Math.Abs(live.Meters[0].Used - 49.0) < 0.01 && Math.Abs(live.Meters[1].Used - 12.0) < 0.01, "remaining_fraction converts accurately to used percentage");
        check(live.Resets.Count == 2 && live.AccountKey is { Length: 16 }, "Reset windows and opaque AccountKey are populated");
        check(!JsonSerializer.Serialize(live).Contains("AccountKey") && !JsonSerializer.Serialize(live).Contains("user-a@example.com"), "Account key/email are never serialized to --status JSON");

        // Weekly-only plan (e.g. Free / AI Plus).
        fake.Next = new AgyUsageResponse(null, new AgyQuotaBucket("gemini-weekly", "Weekly", "weekly", 0.75, null), null, null, HasGeminiGroup: true);
        UsageSnapshot weeklyOnly = provider.Refresh();
        check(weeklyOnly.Status == ProviderStatus.Ok && weeklyOnly.Meters.Count == 1 && Math.Abs(weeklyOnly.Meters[0].Used - 25.0) < 0.01 && weeklyOnly.Resets.Count == 0, "Weekly-only plan renders without fabricating 5h or reset time");

        // Out-of-bounds fractions clamp cleanly; missing fraction yields NoData.
        fake.Next = new AgyUsageResponse(
            new AgyQuotaBucket("gemini-5h", "5h", "5h", 1.2, null),
            new AgyQuotaBucket("gemini-weekly", "Weekly", "weekly", -0.2, null),
            null, null, HasGeminiGroup: true);
        UsageSnapshot clamped = provider.Refresh();
        check(clamped.Meters[0].Used == 0.0 && clamped.Meters[1].Used == 100.0, "Out-of-range remaining fractions clamp to 0..100% used");

        fake.Next = new AgyUsageResponse(
            new AgyQuotaBucket("gemini-5h", "5h", "5h", null, null),
            new AgyQuotaBucket("gemini-weekly", "Weekly", "weekly", null, null),
            null, null, HasGeminiGroup: true);
        UsageSnapshot noData = provider.Refresh();
        check(noData.Status == ProviderStatus.NoData && noData.Meters.Count == 0, "Absent remaining_fraction produces NoData instead of 0%");

        // Cache integration: transient error preserves same-account reading; auth error clears it and enables renewal.
        var cache = new UsageCache();
        fake.Next = new AgyUsageResponse(
            new AgyQuotaBucket("gemini-5h", "5h", "5h", 0.6, fiveReset),
            new AgyQuotaBucket("gemini-weekly", "Weekly", "weekly", 0.8, weekReset),
            null, null, HasGeminiGroup: true);
        fake.Error = null;
        UsageSnapshot ok = cache.Apply(provider.Refresh());
        check(ok.Status == ProviderStatus.Ok, "Gemini cache baseline succeeds");

        fake.Error = new AgyFetchException(AgyFetchErrorKind.Network, "network down");
        UsageSnapshot cached = cache.Apply(provider.Refresh());
        check(cached.Status == ProviderStatus.Ok && cached.Source == UsageDataSource.Cached && cached.Message!.Contains("showing"), "Transient Gemini failure keeps labelled cached reading");

        fake.Error = new AgyFetchException(AgyFetchErrorKind.AuthRequired, "Antigravity login needed");
        UsageSnapshot auth = cache.Apply(provider.Refresh());
        check(auth.Status == ProviderStatus.Unavailable && auth.LoginRenewable && GeminiRenewal.Applies(auth) && !ClaudeRenewal.Applies(auth), "Auth failure clears cache and marks Gemini login renewable");
    }

    private static void RunCliClientTests(string root, Action<bool, string> check)
    {
        // Real cmd.exe invocation through a path containing spaces, '%' and '&'.
        string odd = Path.Combine(root, "agy 100%done & more");
        string workDir = Path.Combine(root, "work");
        Directory.CreateDirectory(odd);
        string payloadPath = Path.Combine(odd, "payload.json");
        File.WriteAllText(payloadPath, "{\"status\":\"SUCCESS\",\"command\":{\"data\":{\"groups\":[{\"name\":\"Gemini Models\",\"buckets\":[{\"id\":\"gemini-weekly\",\"window\":\"weekly\",\"remaining_fraction\":0.7,\"reset_time\":\"2026-12-30T04:40:37Z\"},{\"id\":\"gemini-5h\",\"window\":\"5h\",\"remaining_fraction\":0.4,\"reset_time\":\"2026-12-23T10:50:29Z\"}]}]}}}");
        string fakeCli = Path.Combine(odd, "agy.cmd");
        File.WriteAllText(fakeCli, "@echo off\r\nif \"%1\"==\"usage\" if \"%2\"==\"--json\" (\r\n  type \"%~dp0payload.json\"\r\n  exit /b 0\r\n)\r\nexit /b 2\r\n");

        var client = new AgyUsageClient(TimeSpan.FromSeconds(10), workDir);
        AgyUsageResponse response = client.Fetch(fakeCli);
        check(response.FiveHour?.RemainingFraction == 0.4 && response.Weekly?.RemainingFraction == 0.7, "AgyUsageClient executes CLI paths with spaces, '%' and '&' and parses output");

        // Auth error classification from non-zero exit code.
        string authCli = Path.Combine(odd, "agy-auth.cmd");
        File.WriteAllText(authCli, "@echo off\r\necho Not signed in. Run agy to sign in. 1>&2\r\nexit /b 1\r\n");
        AgyFetchErrorKind? caughtKind = null;
        try { client.Fetch(authCli); }
        catch (AgyFetchException ex) { caughtKind = ex.Kind; }
        check(caughtKind == AgyFetchErrorKind.AuthRequired, "Non-zero auth stderr maps to AuthRequired");

        // Renewal StartInfo passes CLI path via environment variable, never inline command string.
        ProcessStartInfo renewStart = GeminiRenewal.StartInfo(fakeCli, workDir);
        check(!renewStart.UseShellExecute && renewStart.Arguments.StartsWith("/k ", StringComparison.Ordinal) && !renewStart.Arguments.Contains(fakeCli), "Gemini renewal passes agy path through environment variable");
    }

    private static void RunParallelRegistryTests(Action<bool, string> check)
    {
        // Two slow providers should run concurrently in RefreshAll while preserving provider order.
        var p1 = new SlowProvider("codex", 300);
        var p2 = new SlowProvider("gemini", 300);
        var sw = Stopwatch.StartNew();
        var results = new ProviderRegistry(new IProvider[] { p1, p2 }).RefreshAll();
        sw.Stop();
        check(results.Count == 2 && results[0].ProviderId == "codex" && results[1].ProviderId == "gemini", "Parallel RefreshAll preserves provider order");
        check(sw.ElapsedMilliseconds < 550, $"Parallel RefreshAll executes providers concurrently ({sw.ElapsedMilliseconds} ms)");
    }

    private static void RunDynamicTrayAndTooltipTests(string output, Action<bool, string> check)
    {
        UsageSnapshot Make(string id, double weekly, double session = 0, ProviderStatus status = ProviderStatus.Ok, bool renewable = false) =>
            status == ProviderStatus.Ok
                ? new UsageSnapshot(id, id, null,
                    id == "codex" ? new[] { new Meter("Weekly", weekly, 100, "%") } : new[] { new Meter("Session (5h)", session, 100, "%"), new Meter("Weekly", weekly, 100, "%") },
                    Array.Empty<ResetWindow>(), status, null, DateTimeOffset.UtcNow)
                : UsageSnapshot.ForState(id, id, status, "msg") with { LoginRenewable = renewable };

        bool Close(Color a, Color b) => Math.Abs(a.R - b.R) < 8 && Math.Abs(a.G - b.G) < 8 && Math.Abs(a.B - b.B) < 8;

        // 3-bar dynamic icon: Codex black, Claude orange, Gemini green with clear gaps.
        var three = WeeklyIconState.FromSnapshots(new[] { Make("codex", 40), Make("claude", 25, 60), Make("gemini", 50, 80) });
        check(three.ActiveBars.Count == 3 && three.Gemini == 0.5, "3 enabled providers produce 3 active bars and independent Gemini weekly value");
        check(three.Tooltip == "Codex 40% · Claude 25% · Gemini 50%", "3-provider tooltip shows all weekly values");
        using (var icon3 = TrayIconRenderer.Render(three, 128))
        {
            check(Close(icon3.GetPixel(20, 110), TrayIconRenderer.CodexColor), "3-bar left fills in Codex black");
            check(Close(icon3.GetPixel(64, 110), TrayIconRenderer.ClaudeColor), "3-bar center fills in Claude orange");
            check(Close(icon3.GetPixel(108, 110), TrayIconRenderer.GeminiColor), "3-bar right fills in Gemini green");
            check(icon3.GetPixel(42, 64).A == 0 && icon3.GetPixel(86, 64).A == 0, "3-bar icon keeps transparent gaps between all bars");
            check(!Close(icon3.GetPixel(108, 30), TrayIconRenderer.GeminiColor), "Unused upper portion of Gemini bar stays gray");
            check(Close(icon3.GetPixel(94, 30), TrayIconRenderer.GeminiColor), "Gemini green border encloses gray track");
            icon3.Save(Path.Combine(output, "three-bars-128.png"), ImageFormat.Png);
        }
        using (var icon3Small = TrayIconRenderer.Render(three, 16))
        {
            check(icon3Small.Width == 16 && icon3Small.Height == 16, "3-bar icon renders cleanly at 16px");
            icon3Small.Save(Path.Combine(output, "three-bars-16.png"), ImageFormat.Png);
        }

        // 2-bar dynamic icon with Codex + Gemini (Claude disabled) keeps wider 2-bar geometry.
        var twoCodexGemini = WeeklyIconState.FromSnapshots(new[] { Make("codex", 40), Make("gemini", 60) });
        check(twoCodexGemini.ActiveBars.Count == 2, "Disabling Claude switches dynamically to 2 bars");
        using (var icon2 = TrayIconRenderer.Render(twoCodexGemini, 128))
        {
            check(Close(icon2.GetPixel(34, 110), TrayIconRenderer.CodexColor), "2-bar dynamic left fills Codex black");
            check(Close(icon2.GetPixel(94, 110), TrayIconRenderer.GeminiColor), "2-bar dynamic right fills Gemini green");
            check(icon2.GetPixel(64, 64).A == 0, "2-bar dynamic center gap stays transparent");
            icon2.Save(Path.Combine(output, "two-bars-codex-gemini-128.png"), ImageFormat.Png);
        }

        // 1-bar dynamic icon (only Gemini enabled).
        var oneGemini = WeeklyIconState.FromSnapshots(new[] { Make("gemini", 50) });
        check(oneGemini.ActiveBars.Count == 1, "Single enabled provider switches dynamically to 1 centered bar");
        using (var icon1 = TrayIconRenderer.Render(oneGemini, 128))
        {
            check(Close(icon1.GetPixel(64, 110), TrayIconRenderer.GeminiColor), "1-bar dynamic center fills Gemini green");
            check(icon1.GetPixel(10, 64).A == 0 && icon1.GetPixel(118, 64).A == 0, "1-bar dynamic keeps transparent side margins");
            icon1.Save(Path.Combine(output, "one-bar-gemini-128.png"), ImageFormat.Png);
        }

        // Expired Gemini login turns its bar gray and never exceeds Windows' 63-char NotifyIcon limit.
        var worstCase = WeeklyIconState.FromSnapshots(new[]
        {
            Make("codex", 0, 0, ProviderStatus.Unavailable),
            Make("claude", 0, 0, ProviderStatus.Unavailable, renewable: true),
            Make("gemini", 0, 0, ProviderStatus.Unavailable, renewable: true)
        });
        check(worstCase.GeminiNeedsLogin && worstCase.Gemini == null, "Renewable Gemini auth failure sets GeminiNeedsLogin");
        string fullWorst = worstCase.FormatTooltip("PREVIEW · ", " · local/cached");
        check(fullWorst.Length <= 63 && fullWorst.Contains("Gem") && fullWorst.Contains("login"), $"Worst-case 3-provider tooltip fits 63-char Windows limit without cutting off Gemini ({fullWorst})");
        using (var expiredIcon = TrayIconRenderer.Render(worstCase, 128))
        {
            check(Close(expiredIcon.GetPixel(94, 40), TrayIconRenderer.ExpiredColor), "Expired Gemini bar outline turns gray");
        }
    }

    private sealed class FakeAgyClient : IAgyUsageClient
    {
        public int Calls;
        public AgyUsageResponse? Next;
        public Exception? Error;
        public AgyUsageResponse Fetch(string cliPath)
        {
            Calls++;
            if (Error != null) throw Error;
            return Next ?? new AgyUsageResponse(null, null, null, null, HasGeminiGroup: false);
        }
    }

    private sealed class SlowProvider(string id, int delayMs) : IProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public bool IsInstalled() => true;
        public UsageSnapshot Refresh()
        {
            Thread.Sleep(delayMs);
            return UsageSnapshot.ForState(id, id, ProviderStatus.Ok, null);
        }
    }
}
