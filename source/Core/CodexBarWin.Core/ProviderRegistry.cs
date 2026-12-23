using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CodexBarWin.Core.Models;
using CodexBarWin.Core.Providers;

namespace CodexBarWin.Core;

public sealed class ProviderRegistry
{
    private readonly IReadOnlyList<IProvider> _providers;

    public IReadOnlyList<IProvider> Providers => _providers;

    public ProviderRegistry(IEnumerable<IProvider> providers)
    {
        _providers = providers.ToList();
    }

    public static ProviderRegistry CreateDefault()
    {
        string environmentVariable = Environment.GetEnvironmentVariable("CODEXBARWIN_NO_NETWORK");
        bool flag = ((environmentVariable == "1" || environmentVariable == "true") ? true : false);
        bool flag2 = flag;
        Diag.Log($"registry: NO_NETWORK={environmentVariable ?? "<null>"} noNetwork={flag2}");
        IClaudeUsageClient usageClient = (flag2 ? null : new ClaudeUsageClient());
        ICodexUsageClient usageClient2 = (flag2 ? null : new CodexUsageClient());
        IAgyUsageClient usageClient3 = (flag2 ? null : new AgyUsageClient());
        return new ProviderRegistry(new IProvider[3]
        {
            new CodexProvider(usageClient2),
            new ClaudeProvider(usageClient),
            new GeminiProvider(usageClient3)
        });
    }

    public IReadOnlyList<UsageSnapshot> RefreshAll()
    {
        if (_providers.Count <= 1)
        {
            return _providers.Select(SafeRefresh).ToList();
        }
        UsageSnapshot[] results = new UsageSnapshot[_providers.Count];
        Parallel.For(0, _providers.Count, i => results[i] = SafeRefresh(_providers[i]));
        return results;
    }

    private static UsageSnapshot SafeRefresh(IProvider p)
    {
        try
        {
            return p.Refresh();
        }
        catch (Exception ex)
        {
            return UsageSnapshot.ForState(p.Id, p.DisplayName, ProviderStatus.Error, ex.Message);
        }
    }
}
