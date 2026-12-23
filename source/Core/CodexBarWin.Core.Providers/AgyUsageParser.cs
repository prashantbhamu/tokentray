using System;
using System.Globalization;
using System.Text.Json;

namespace CodexBarWin.Core.Providers;

public static class AgyUsageParser
{
    public static AgyUsageResponse? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            JsonElement root = document.RootElement;
            if (TryGetString(root, "status") is { } status &&
                !string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            JsonElement data = TryGetDataObject(root);
            string? plan = FirstString(data, "plan", "plan_tier", "tier")
                ?? FirstString(root, "plan", "plan_tier", "tier");
            string? accountId = FirstString(data, "email", "account_id")
                ?? FirstString(root, "email", "account_id");

            if (!TryFindGroupsArray(root, data, out JsonElement groups))
            {
                return new AgyUsageResponse(null, null, FormatPlan(plan), accountId, HasGeminiGroup: false);
            }

            AgyQuotaBucket? fiveHour = null;
            AgyQuotaBucket? weekly = null;
            bool hasGeminiGroup = false;

            foreach (JsonElement group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object || !IsGeminiGroup(group))
                {
                    continue;
                }
                hasGeminiGroup = true;
                if (!group.TryGetProperty("buckets", out JsonElement buckets) || buckets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (JsonElement bucketElement in buckets.EnumerateArray())
                {
                    if (bucketElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    AgyQuotaBucket bucket = ParseBucket(bucketElement);
                    if (IsFiveHourBucket(bucket))
                    {
                        fiveHour ??= bucket;
                    }
                    else if (IsWeeklyBucket(bucket))
                    {
                        weekly ??= bucket;
                    }
                }
            }

            return new AgyUsageResponse(fiveHour, weekly, FormatPlan(plan), accountId, hasGeminiGroup);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? TryExtractErrorMessage(string? stdout, string? stderr)
    {
        if (!string.IsNullOrWhiteSpace(stdout))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(stdout);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    JsonElement root = document.RootElement;
                    string? jsonError = FirstString(root, "error", "message", "response");
                    if (!string.IsNullOrWhiteSpace(jsonError))
                    {
                        return FirstLine(jsonError);
                    }
                    if (root.TryGetProperty("error", out JsonElement errObj) && errObj.ValueKind == JsonValueKind.Object)
                    {
                        string? nested = FirstString(errObj, "message", "detail", "error");
                        if (!string.IsNullOrWhiteSpace(nested))
                        {
                            return FirstLine(nested);
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        string? fromStderr = FirstLine(stderr);
        if (!string.IsNullOrWhiteSpace(fromStderr))
        {
            return fromStderr;
        }
        return FirstLine(stdout);
    }

    public static bool LooksLikeAuthError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }
        return ContainsAny(message,
            "not logged in",
            "not signed in",
            "sign in",
            "log in",
            "login required",
            "login expired",
            "unauthenticated",
            "unauthorized",
            "authenticate",
            "authentication",
            "no account",
            "credentials",
            "401",
            "403");
    }

    public static bool LooksLikeRateLimit(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }
        return ContainsAny(message, "rate limit", "rate-limit", "too many requests", "429");
    }

    public static bool LooksLikeNetworkError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }
        return ContainsAny(message,
            "connection",
            "network",
            "dns",
            "no such host",
            "dial tcp",
            "eof",
            "timed out",
            "timeout",
            "unreachable",
            "offline",
            "tls");
    }

    private static JsonElement TryGetDataObject(JsonElement root)
    {
        if (root.TryGetProperty("command", out JsonElement command) &&
            command.ValueKind == JsonValueKind.Object &&
            command.TryGetProperty("data", out JsonElement commandData) &&
            commandData.ValueKind == JsonValueKind.Object)
        {
            return commandData;
        }
        if (root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object)
        {
            return data;
        }
        return root;
    }

    private static bool TryFindGroupsArray(JsonElement root, JsonElement data, out JsonElement groups)
    {
        if (data.TryGetProperty("groups", out groups) && groups.ValueKind == JsonValueKind.Array)
        {
            return true;
        }
        if (root.TryGetProperty("groups", out groups) && groups.ValueKind == JsonValueKind.Array)
        {
            return true;
        }
        groups = default;
        return false;
    }

    private static bool IsGeminiGroup(JsonElement group)
    {
        string? name = TryGetString(group, "name");
        if (name != null && name.Contains("gemini", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (group.TryGetProperty("buckets", out JsonElement buckets) && buckets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                string? id = TryGetString(bucket, "id");
                if (id != null && id.StartsWith("gemini", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static AgyQuotaBucket ParseBucket(JsonElement bucket)
    {
        string? id = TryGetString(bucket, "id");
        string? name = TryGetString(bucket, "name");
        string? window = TryGetString(bucket, "window");
        double? remaining = TryGetDouble(bucket, "remaining_fraction");
        DateTimeOffset? resetsAt = ParseTimestamp(FirstString(bucket, "reset_time", "resets_at"));
        return new AgyQuotaBucket(id, name, window, remaining, resetsAt);
    }

    private static bool IsFiveHourBucket(AgyQuotaBucket bucket)
    {
        if (bucket.Window is { } w &&
            (w.Equals("5h", StringComparison.OrdinalIgnoreCase) ||
             w.Equals("five_hour", StringComparison.OrdinalIgnoreCase) ||
             w.Equals("5_hour", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (bucket.Id is { } id && id.EndsWith("-5h", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return bucket.Name is { } name &&
            (name.Contains("five hour", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("5-hour", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("5 hour", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsWeeklyBucket(AgyQuotaBucket bucket)
    {
        if (bucket.Window is { } w &&
            (w.Equals("weekly", StringComparison.OrdinalIgnoreCase) ||
             w.Equals("7d", StringComparison.OrdinalIgnoreCase) ||
             w.Equals("seven_day", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (bucket.Id is { } id && id.EndsWith("-weekly", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return bucket.Name is { } name && name.Contains("weekly", StringComparison.OrdinalIgnoreCase);
    }

    private static DateTimeOffset? ParseTimestamp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed)
            ? parsed
            : null;
    }

    private static string? FormatPlan(string? plan)
    {
        if (string.IsNullOrWhiteSpace(plan))
        {
            return null;
        }
        string trimmed = plan.Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }

    private static string? FirstString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            string? value = TryGetString(obj, name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }
        return null;
    }

    private static string? TryGetString(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }
        return null;
    }

    private static double? TryGetDouble(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double result) && double.IsFinite(result))
        {
            return result;
        }
        return null;
    }

    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        foreach (string rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            return line.Length > 200 ? line.Substring(0, 200) : line;
        }
        return null;
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        foreach (string needle in needles)
        {
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
