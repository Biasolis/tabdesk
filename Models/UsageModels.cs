namespace TabDeck.Models;

public sealed class AiUsageSnapshot
{
    public DateTimeOffset GeneratedAt { get; set; }
    public ProviderUsageSummary Claude { get; set; } = new() { Provider = "Claude" };
    public ProviderUsageSummary Gemini { get; set; } = new() { Provider = "Gemini" };
    public List<DailyUsagePoint> DailyHistory { get; set; } = [];
    public List<AiSessionSummary> RecentSessions { get; set; } = [];
}

public sealed class ProviderUsageSummary
{
    public string Provider { get; set; } = string.Empty;
    public TokenStats Today { get; set; } = new();
    public TokenStats Last7Days { get; set; } = new();
    public TokenStats AllTime { get; set; } = new();
    public List<ModelUsageBreakdown> ByModel { get; set; } = [];
    public string DataSourcePath { get; set; } = string.Empty;
}

public sealed class TokenStats
{
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheCreationTokens { get; set; }
    public long ThinkingTokens { get; set; }
    public int Messages { get; set; }
    public int Sessions { get; set; }
    public double EstimatedCostUsd { get; set; }

    public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheCreationTokens;
}

public sealed class ModelUsageBreakdown
{
    public string Model { get; set; } = string.Empty;
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheCreationTokens { get; set; }
    public int Messages { get; set; }
    public double EstimatedCostUsd { get; set; }
    public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheCreationTokens;
}

public sealed class DailyUsagePoint
{
    public string Date { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public long ClaudeTokens { get; set; }
    public long GeminiTokens { get; set; }
    public int ClaudeMessages { get; set; }
    public int GeminiMessages { get; set; }
}

public sealed class AiSessionSummary
{
    public string Provider { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public DateTimeOffset LastActivity { get; set; }
    public long TotalTokens { get; set; }
    public long OutputTokens { get; set; }
    public int Messages { get; set; }
}
