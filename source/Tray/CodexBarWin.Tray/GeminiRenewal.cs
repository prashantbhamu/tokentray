using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CodexBarWin.Core.Models;
using CodexBarWin.Core.Providers;

namespace CodexBarWin.Tray;

/// <summary>
/// Opens the official Antigravity CLI in a visible terminal so the user can sign in or renew login.
/// TokenTray never touches Antigravity credentials directly.
/// </summary>
internal static class GeminiRenewal
{
    private static Process? _terminal;

    public static bool Applies(UsageSnapshot snapshot) => snapshot.ProviderId == "gemini" && snapshot.LoginRenewable;

    internal static string TerminalArguments() => $"/k \"\"%{AgyUsageClient.CliVariable}%\"\"";

    internal static ProcessStartInfo StartInfo(string cli, string folder)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), TerminalArguments())
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = folder
        };
        start.Environment[AgyUsageClient.CliVariable] = cli;
        return start;
    }

    public static bool TryOpen(out string? error)
    {
        error = null;
        if (IsRunning(_terminal)) return true;
        string? cli = AgyCliLocator.FindCli();
        if (cli == null)
        {
            error = "Antigravity CLI (agy) was not found. Install agy, then run agy in a terminal to sign in.";
            return false;
        }
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CodexBarWin", "agy-renew");
            Directory.CreateDirectory(folder);
            _terminal?.Dispose();
            _terminal = Process.Start(StartInfo(cli, folder));
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error = "Antigravity CLI could not be opened: " + ex.Message;
            return false;
        }
    }

    private static bool IsRunning(Process? process)
    {
        try { return process != null && !process.HasExited; }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; }
    }
}
