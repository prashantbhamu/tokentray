using System;
using System.IO;
using System.Security;

namespace CodexBarWin.Core.Providers;

public static class AgyCliLocator
{
    public const string DefaultInstallHint = "Antigravity CLI (agy) not found — install agy and sign in";

    public static string? FindCli(string? path = null, string? localAppData = null)
    {
        string searchPath = path ?? CurrentPath();
        foreach (string entry in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string directory = entry.Trim('"');
            // A relative PATH entry would resolve against TokenTray's working folder, so it is never trusted.
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }
            foreach (string extension in new[] { ".exe", ".cmd", ".bat" })
            {
                string candidate = Path.Combine(directory, "agy" + extension);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        string appData = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(appData))
        {
            return null;
        }
        string native = Path.Combine(appData, "agy", "bin", "agy.exe");
        return File.Exists(native) ? native : null;
    }

    internal static string CurrentPath()
    {
        static string Read(EnvironmentVariableTarget target)
        {
            try
            {
                return Environment.ExpandEnvironmentVariables(Environment.GetEnvironmentVariable("PATH", target) ?? "");
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                return "";
            }
        }

        return string.Join(Path.PathSeparator,
            Environment.GetEnvironmentVariable("PATH") ?? "",
            Read(EnvironmentVariableTarget.User),
            Read(EnvironmentVariableTarget.Machine));
    }
}
