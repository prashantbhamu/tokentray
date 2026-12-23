using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace CodexBarWin.Core.Providers;

public sealed class AgyUsageClient : IAgyUsageClient
{
    public const string CliVariable = "TOKENTRAY_AGY_CLI";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30.0);

    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(5.0);

    private static DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;

    private readonly TimeSpan _timeout;

    private readonly string? _workingDirectory;

    public AgyUsageClient(TimeSpan? timeout = null, string? workingDirectory = null)
    {
        _timeout = timeout ?? DefaultTimeout;
        _workingDirectory = workingDirectory;
    }

    public AgyUsageResponse Fetch(string cliPath)
    {
        if (string.IsNullOrWhiteSpace(cliPath) || !File.Exists(cliPath))
        {
            throw new AgyFetchException(AgyFetchErrorKind.NotInstalled, AgyCliLocator.DefaultInstallHint);
        }
        if (DateTimeOffset.UtcNow < _blockedUntil)
        {
            throw new AgyFetchException(AgyFetchErrorKind.RateLimited, "Antigravity usage check is rate-limited — cooling down");
        }

        string workDir = EnsureWorkingDirectory();
        ProcessStartInfo start = BuildStartInfo(cliPath, workDir);
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            throw new AgyFetchException(AgyFetchErrorKind.CliError, "Antigravity CLI could not be started: " + ex.Message);
        }
        if (process == null)
        {
            throw new AgyFetchException(AgyFetchErrorKind.CliError, "Antigravity CLI process did not start");
        }

        using (process)
        {
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)Math.Max(1000, _timeout.TotalMilliseconds)))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                throw new AgyFetchException(AgyFetchErrorKind.Timeout, "Antigravity CLI timed out checking usage");
            }

            string stdout = stdoutTask.GetAwaiter().GetResult();
            string stderr = stderrTask.GetAwaiter().GetResult();
            if (process.ExitCode == 0)
            {
                AgyUsageResponse? parsed = AgyUsageParser.Parse(stdout);
                if (parsed != null)
                {
                    Diag.Log($"gemini: agy usage ok 5h={parsed.FiveHour?.RemainingFraction} weekly={parsed.Weekly?.RemainingFraction}");
                    return parsed;
                }
            }

            string? detail = AgyUsageParser.TryExtractErrorMessage(stdout, stderr);
            Diag.Log($"gemini: agy usage exit={process.ExitCode} detail={detail ?? "<none>"}");
            if (AgyUsageParser.LooksLikeAuthError(detail))
            {
                throw new AgyFetchException(AgyFetchErrorKind.AuthRequired, "Antigravity login needed — open Antigravity CLI to sign in");
            }
            if (AgyUsageParser.LooksLikeRateLimit(detail))
            {
                _blockedUntil = DateTimeOffset.UtcNow + Cooldown;
                throw new AgyFetchException(AgyFetchErrorKind.RateLimited, "Antigravity usage check is rate-limited — retry in a few minutes");
            }
            if (AgyUsageParser.LooksLikeNetworkError(detail))
            {
                throw new AgyFetchException(AgyFetchErrorKind.Network, detail ?? "Antigravity usage network error");
            }
            if (process.ExitCode == 0)
            {
                throw new AgyFetchException(AgyFetchErrorKind.Invalid, detail ?? "Antigravity usage response could not be parsed");
            }
            throw new AgyFetchException(AgyFetchErrorKind.CliError, detail ?? $"Antigravity CLI exited with code {process.ExitCode}");
        }
    }

    internal static ProcessStartInfo BuildStartInfo(string cliPath, string workingDirectory)
    {
        bool isBatch = cliPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            cliPath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        if (isBatch)
        {
            var batchStart = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /s /c \"\"%{CliVariable}%\" usage --json\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = workingDirectory
            };
            batchStart.Environment[CliVariable] = cliPath;
            return batchStart;
        }

        var exeStart = new ProcessStartInfo(cliPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory
        };
        exeStart.ArgumentList.Add("usage");
        exeStart.ArgumentList.Add("--json");
        return exeStart;
    }

    private string EnsureWorkingDirectory()
    {
        string folder = _workingDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "CodexBarWin",
            "agy-usage");
        try
        {
            Directory.CreateDirectory(folder);
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Path.GetTempPath();
        }
    }
}
