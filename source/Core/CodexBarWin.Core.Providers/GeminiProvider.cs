using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using CodexBarWin.Core.Models;

namespace CodexBarWin.Core.Providers;

public sealed class GeminiProvider : IProvider
{
    private readonly IAgyUsageClient? _usageClient;

    private readonly Func<string?> _cliLocator;

    public string Id => "gemini";

    public string DisplayName => "Gemini";

    public GeminiProvider(IAgyUsageClient? usageClient = null, Func<string?>? cliLocator = null)
    {
        _usageClient = usageClient;
        _cliLocator = cliLocator ?? (() => AgyCliLocator.FindCli());
    }

    public bool IsInstalled()
    {
        return _cliLocator() != null;
    }

    public UsageSnapshot Refresh()
    {
        string? cliPath = _cliLocator();
        if (string.IsNullOrEmpty(cliPath))
        {
            return UsageSnapshot.ForState(Id, DisplayName, ProviderStatus.NotInstalled, AgyCliLocator.DefaultInstallHint);
        }
        if (_usageClient == null)
        {
            Diag.Log("gemini: usage client not configured (network off)");
            return UsageSnapshot.ForState(Id, DisplayName, ProviderStatus.NoData, "network disabled; Antigravity usage isn't stored locally");
        }

        try
        {
            AgyUsageResponse response = _usageClient.Fetch(cliPath);
            return BuildSnapshot(response);
        }
        catch (AgyFetchException ex) when (ex.Kind == AgyFetchErrorKind.NotInstalled)
        {
            return UsageSnapshot.ForState(Id, DisplayName, ProviderStatus.NotInstalled, ex.Message);
        }
        catch (AgyFetchException ex) when (ex.Kind == AgyFetchErrorKind.AuthRequired)
        {
            Diag.Log("gemini: auth required → " + ex.Message);
            return UsageSnapshot.ForState(Id, DisplayName, ProviderStatus.Unavailable, ex.Message) with { LoginRenewable = true };
        }
        catch (AgyFetchException ex)
        {
            Diag.Log($"gemini: fetch {ex.Kind}: {ex.Message}");
            return UsageSnapshot.ForState(Id, DisplayName, ProviderStatus.Error, ex.Message);
        }
    }

    private UsageSnapshot BuildSnapshot(AgyUsageResponse response)
    {
        var meters = new List<Meter>();
        var resets = new List<ResetWindow>();
        AddBucket(meters, resets, "Session (5h)", response.FiveHour);
        AddBucket(meters, resets, "Weekly", response.Weekly);
        if (meters.Count == 0)
        {
            string message = response.HasGeminiGroup
                ? "Gemini quota info unavailable for this plan"
                : "no Gemini quota limits reported by Antigravity";
            return UsageSnapshot.ForState(Id, DisplayName, ProviderStatus.NoData, message, response.Plan);
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new UsageSnapshot(
            Id,
            DisplayName,
            response.Plan,
            meters,
            resets,
            ProviderStatus.Ok,
            null,
            now,
            UsageDataSource.Live,
            now,
            HashAccountKey(response.AccountId));
    }

    private static void AddBucket(List<Meter> meters, List<ResetWindow> resets, string label, AgyQuotaBucket? bucket)
    {
        if (bucket?.RemainingFraction is not { } remaining || !double.IsFinite(remaining))
        {
            return;
        }
        double usedPercent = Math.Clamp((1.0 - remaining) * 100.0, 0.0, 100.0);
        meters.Add(new Meter(label, usedPercent, 100.0, "%"));
        if (bucket.ResetsAt is { } resetsAt)
        {
            resets.Add(new ResetWindow(label, resetsAt));
        }
    }

    private static string? HashAccountKey(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("gemini:" + accountId.Trim().ToLowerInvariant()));
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }
}
