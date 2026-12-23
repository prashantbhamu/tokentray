using System;

namespace CodexBarWin.Core.Providers;

public sealed record AgyQuotaBucket(
    string? Id,
    string? Name,
    string? Window,
    double? RemainingFraction,
    DateTimeOffset? ResetsAt);

public sealed record AgyUsageResponse(
    AgyQuotaBucket? FiveHour,
    AgyQuotaBucket? Weekly,
    string? Plan,
    string? AccountId,
    bool HasGeminiGroup);

public enum AgyFetchErrorKind
{
    NotInstalled,
    AuthRequired,
    RateLimited,
    Network,
    Timeout,
    Invalid,
    CliError
}

public sealed class AgyFetchException : Exception
{
    public AgyFetchErrorKind Kind { get; }

    public AgyFetchException(AgyFetchErrorKind kind, string message)
        : base(message)
    {
        Kind = kind;
    }
}

public interface IAgyUsageClient
{
    AgyUsageResponse Fetch(string cliPath);
}
