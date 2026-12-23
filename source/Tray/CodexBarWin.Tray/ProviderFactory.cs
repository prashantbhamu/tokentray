using System;
using System.Collections.Generic;
using System.IO;
using CodexBarWin.Core;
using CodexBarWin.Core.Providers;

namespace CodexBarWin.Tray;

internal static class ProviderFactory
{
    internal static bool NetworkAllowed(bool setting, string? noNetwork) => setting &&
        noNetwork != "1" && !string.Equals(noNetwork, "true", StringComparison.OrdinalIgnoreCase);

    public static ProviderRegistry Create(AppSettings settings, bool preview = false)
    {
        string? noNetwork = Environment.GetEnvironmentVariable("CODEXBARWIN_NO_NETWORK");
        var providers = new List<IProvider>();
        if (settings.CodexEnabled)
            providers.Add(new CodexProvider(NetworkAllowed(settings.CodexUseNetwork, noNetwork) ? new CodexUsageClient() : null));
        if (settings.ClaudeEnabled)
        {
            string mainStore = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CodexBarWin");
            string store = preview ? Path.Combine(mainStore, "provider-fixes-preview") : mainStore;
            // Never rotate Claude tokens: the new refresh token can't be written back to Claude Code's
            // credentials, so refreshing here would sign the CLI out.
            providers.Add(new ClaudeProvider(NetworkAllowed(settings.ClaudeUseNetwork, noNetwork) ? new ClaudeUsageClient() : null,
                tokenStoreDir: store, allowTokenRefresh: false, legacyTokenStoreDir: preview ? mainStore : null));
        }
        if (settings.GeminiEnabled)
            providers.Add(new GeminiProvider(NetworkAllowed(settings.GeminiUseNetwork, noNetwork) ? new AgyUsageClient() : null));
        return new ProviderRegistry(providers);
    }
}
