using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using TabDeck.Models;

namespace TabDeck.Services;

/// <summary>
/// Parses local Claude Code (.claude) and Gemini / Antigravity (.gemini) session logs
/// with per-file timestamp/size caching.
/// </summary>
public sealed class AiUsageService
{
    private sealed record CachedFileEntry(
        DateTime LastWriteUtc,
        long Length,
        List<ParsedRecord> Records,
        string SessionId,
        string Title,
        string Project);

    private sealed record ParsedRecord(
        string Provider,
        string SessionId,
        string Model,
        DateTimeOffset Timestamp,
        long InputTokens,
        long OutputTokens,
        long CacheReadTokens,
        long CacheCreationTokens,
        long ThinkingTokens);

    private readonly string _claudeProjectsDir;
    private readonly List<string> _geminiRoots;
    private readonly ConcurrentDictionary<string, CachedFileEntry> _fileCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private AiUsageSnapshot? _lastSnapshot;
    private DateTimeOffset _lastSnapshotAt = DateTimeOffset.MinValue;

    public AiUsageService(IConfiguration configuration)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var configuredClaude = configuration["Paths:ClaudeProjectsDir"];
        _claudeProjectsDir = string.IsNullOrWhiteSpace(configuredClaude)
            ? Path.Combine(userProfile, ".claude", "projects")
            : configuredClaude;

        var configuredGemini = configuration.GetSection("Paths:GeminiBrainDirs").Get<string[]>() ?? [];
        _geminiRoots = configuredGemini
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (_geminiRoots.Count == 0)
        {
            _geminiRoots.Add(Path.Combine(userProfile, ".gemini", "antigravity-cli", "brain"));
            _geminiRoots.Add(Path.Combine(userProfile, ".gemini", "antigravity", "brain"));
            _geminiRoots.Add(Path.Combine(userProfile, ".gemini", "tmp"));
        }
    }

    public async Task<AiUsageSnapshot> GetUsageSnapshotAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _lastSnapshot is not null && (DateTimeOffset.UtcNow - _lastSnapshotAt) < TimeSpan.FromSeconds(5))
        {
            return _lastSnapshot;
        }

        await _refreshLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _lastSnapshot is not null && (DateTimeOffset.UtcNow - _lastSnapshotAt) < TimeSpan.FromSeconds(5))
            {
                return _lastSnapshot;
            }

            var snapshot = await Task.Run(() => BuildSnapshot(ct), ct);
            _lastSnapshot = snapshot;
            _lastSnapshotAt = DateTimeOffset.UtcNow;
            return snapshot;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private AiUsageSnapshot BuildSnapshot(CancellationToken ct)
    {
        var claudeEntries = ScanClaudeFiles(ct);
        var geminiEntries = ScanGeminiFiles(ct);

        var nowLocal = DateTimeOffset.Now;
        var todayLocal = nowLocal.Date;
        var sevenDaysAgo = todayLocal.AddDays(-6);
        var fourteenDaysAgo = todayLocal.AddDays(-13);

        var claudeSummary = SummarizeProvider("Claude", _claudeProjectsDir, claudeEntries, todayLocal, sevenDaysAgo);
        var geminiSummary = SummarizeProvider(
            "Gemini",
            string.Join(" | ", _geminiRoots.Where(Directory.Exists)),
            geminiEntries,
            todayLocal,
            sevenDaysAgo);

        var dailyMap = new Dictionary<DateTime, DailyUsagePoint>();
        for (var d = fourteenDaysAgo; d <= todayLocal; d = d.AddDays(1))
        {
            dailyMap[d] = new DailyUsagePoint
            {
                Date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Label = d.ToString("dd/MM", CultureInfo.InvariantCulture)
            };
        }

        foreach (var rec in claudeEntries.SelectMany(e => e.Records))
        {
            var localDay = rec.Timestamp.ToLocalTime().Date;
            if (dailyMap.TryGetValue(localDay, out var pt))
            {
                pt.ClaudeTokens += rec.InputTokens + rec.OutputTokens + rec.CacheReadTokens + rec.CacheCreationTokens;
                pt.ClaudeMessages++;
            }
        }

        foreach (var rec in geminiEntries.SelectMany(e => e.Records))
        {
            var localDay = rec.Timestamp.ToLocalTime().Date;
            if (dailyMap.TryGetValue(localDay, out var pt))
            {
                pt.GeminiTokens += rec.InputTokens + rec.OutputTokens + rec.CacheReadTokens + rec.CacheCreationTokens;
                pt.GeminiMessages++;
            }
        }

        var sessions = claudeEntries
            .Concat(geminiEntries)
            .Where(e => e.Records.Count > 0)
            .Select(e =>
            {
                var last = e.Records.Max(r => r.Timestamp);
                var primaryModel = e.Records
                    .GroupBy(r => r.Model)
                    .OrderByDescending(g => g.Count())
                    .Select(g => g.Key)
                    .FirstOrDefault() ?? "unknown";

                return new AiSessionSummary
                {
                    Provider = e.Records[0].Provider,
                    SessionId = e.SessionId,
                    Title = string.IsNullOrWhiteSpace(e.Title) ? e.SessionId : e.Title,
                    Project = e.Project,
                    Model = primaryModel,
                    LastActivity = last,
                    TotalTokens = e.Records.Sum(r => r.InputTokens + r.OutputTokens + r.CacheReadTokens + r.CacheCreationTokens),
                    OutputTokens = e.Records.Sum(r => r.OutputTokens),
                    Messages = e.Records.Count
                };
            })
            .OrderByDescending(s => s.LastActivity)
            .Take(20)
            .ToList();

        return new AiUsageSnapshot
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Claude = claudeSummary,
            Gemini = geminiSummary,
            DailyHistory = dailyMap.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList(),
            RecentSessions = sessions
        };
    }

    private List<CachedFileEntry> ScanClaudeFiles(CancellationToken ct)
    {
        var results = new List<CachedFileEntry>();
        if (!Directory.Exists(_claudeProjectsDir))
        {
            return results;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(_claudeProjectsDir, "*.jsonl", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var fi = new FileInfo(file);
                if (!fi.Exists || fi.Length == 0)
                {
                    continue;
                }

                if (_fileCache.TryGetValue(file, out var cached) &&
                    cached.LastWriteUtc == fi.LastWriteTimeUtc &&
                    cached.Length == fi.Length)
                {
                    results.Add(cached);
                    continue;
                }

                var parsed = ParseClaudeJsonl(fi);
                _fileCache[file] = parsed;
                results.Add(parsed);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Ignore transient file access errors
        }

        return results;
    }

    private List<CachedFileEntry> ScanGeminiFiles(CancellationToken ct)
    {
        var results = new List<CachedFileEntry>();

        foreach (var root in _geminiRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                // 1) Antigravity transcript.jsonl files
                foreach (var file in Directory.EnumerateFiles(root, "transcript.jsonl", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var fi = new FileInfo(file);
                    if (!fi.Exists || fi.Length == 0)
                    {
                        continue;
                    }

                    if (_fileCache.TryGetValue(file, out var cached) &&
                        cached.LastWriteUtc == fi.LastWriteTimeUtc &&
                        cached.Length == fi.Length)
                    {
                        results.Add(cached);
                        continue;
                    }

                    var parsed = ParseAntigravityTranscript(fi);
                    _fileCache[file] = parsed;
                    results.Add(parsed);
                }

                // 2) Standard Gemini CLI session-*.json files if present
                foreach (var file in Directory.EnumerateFiles(root, "session-*.json", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var fi = new FileInfo(file);
                    if (!fi.Exists || fi.Length == 0)
                    {
                        continue;
                    }

                    if (_fileCache.TryGetValue(file, out var cached) &&
                        cached.LastWriteUtc == fi.LastWriteTimeUtc &&
                        cached.Length == fi.Length)
                    {
                        results.Add(cached);
                        continue;
                    }

                    var parsed = ParseGeminiCliSession(fi);
                    _fileCache[file] = parsed;
                    results.Add(parsed);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ignore transient file access errors
            }
        }

        return results;
    }

    private static CachedFileEntry ParseClaudeJsonl(FileInfo fi)
    {
        var dedupByMsgId = new Dictionary<string, ParsedRecord>(StringComparer.Ordinal);
        var sessionId = Path.GetFileNameWithoutExtension(fi.Name);
        var title = string.Empty;
        var project = FormatClaudeProjectFolder(fi.Directory?.Name ?? string.Empty);

        // Check sibling custom-title.json if available
        try
        {
            var customTitleFile = Path.Combine(fi.DirectoryName ?? string.Empty, sessionId, "custom-title.json");
            if (File.Exists(customTitleFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(customTitleFile));
                if (doc.RootElement.TryGetProperty("customTitle", out var ctEl) && ctEl.ValueKind == JsonValueKind.String)
                {
                    title = ctEl.GetString() ?? string.Empty;
                }
            }
        }
        catch
        {
            // Ignore optional title file
        }

        using var stream = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                if (root.TryGetProperty("sessionId", out var sidEl) && sidEl.ValueKind == JsonValueKind.String)
                {
                    var s = sidEl.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        sessionId = s;
                    }
                }

                if (root.TryGetProperty("cwd", out var cwdEl) && cwdEl.ValueKind == JsonValueKind.String)
                {
                    var cwd = cwdEl.GetString();
                    if (!string.IsNullOrWhiteSpace(cwd))
                    {
                        project = Path.GetFileName(cwd.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : cwd;
                    }
                }

                var entryType = root.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;

                if (string.IsNullOrEmpty(title) && entryType == "user" &&
                    root.TryGetProperty("message", out var userMsg) &&
                    userMsg.TryGetProperty("content", out var contentEl) &&
                    contentEl.ValueKind == JsonValueKind.String)
                {
                    title = TruncateTitle(contentEl.GetString());
                }

                if (entryType != "assistant" || !root.TryGetProperty("message", out var msgEl))
                {
                    continue;
                }

                if (!msgEl.TryGetProperty("usage", out var usageEl) || usageEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var msgId = msgEl.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                    ? idEl.GetString() ?? Guid.NewGuid().ToString("N")
                    : (root.TryGetProperty("uuid", out var uuidEl) ? uuidEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N"));

                var model = msgEl.TryGetProperty("model", out var modelEl) && modelEl.ValueKind == JsonValueKind.String
                    ? modelEl.GetString() ?? "claude"
                    : "claude";

                if (model.StartsWith("<", StringComparison.Ordinal))
                {
                    continue; // Skip synthetic internal entries
                }

                var ts = ParseTimestamp(root, "timestamp", fi.LastWriteTimeUtc);
                var input = ReadLong(usageEl, "input_tokens");
                var output = ReadLong(usageEl, "output_tokens");
                var cacheRead = ReadLong(usageEl, "cache_read_input_tokens");
                var cacheCreate = ReadLong(usageEl, "cache_creation_input_tokens");
                long thinking = 0;
                if (usageEl.TryGetProperty("output_tokens_details", out var detailsEl) && detailsEl.ValueKind == JsonValueKind.Object)
                {
                    thinking = ReadLong(detailsEl, "thinking_tokens");
                }

                var record = new ParsedRecord("Claude", sessionId, model, ts, input, output, cacheRead, cacheCreate, thinking);
                if (!dedupByMsgId.TryGetValue(msgId, out var existing) ||
                    (record.OutputTokens + record.InputTokens + record.CacheReadTokens) >= (existing.OutputTokens + existing.InputTokens + existing.CacheReadTokens))
                {
                    dedupByMsgId[msgId] = record;
                }
            }
            catch
            {
                // Skip malformed JSON line
            }
        }

        return new CachedFileEntry(
            fi.LastWriteTimeUtc,
            fi.Length,
            dedupByMsgId.Values.ToList(),
            sessionId,
            title,
            project);
    }

    private static CachedFileEntry ParseAntigravityTranscript(FileInfo fi)
    {
        var records = new List<ParsedRecord>();
        var sessionId = fi.Directory?.Parent?.Parent?.Name ?? Path.GetFileNameWithoutExtension(fi.Name);
        var title = string.Empty;

        using var stream = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var source = root.TryGetProperty("source", out var srcEl) ? srcEl.GetString() : null;

                if (string.IsNullOrEmpty(title) && source == "USER_EXPLICIT" &&
                    root.TryGetProperty("content", out var contentEl) &&
                    contentEl.ValueKind == JsonValueKind.String)
                {
                    title = ExtractUserRequestTitle(contentEl.GetString());
                }

                if (source != "MODEL")
                {
                    continue;
                }

                if (!root.TryGetProperty("input_tokens", out _) && !root.TryGetProperty("output_tokens", out _))
                {
                    continue;
                }

                var model = root.TryGetProperty("model", out var modelEl) && modelEl.ValueKind == JsonValueKind.String
                    ? modelEl.GetString() ?? "gemini"
                    : "gemini";
                var ts = ParseTimestamp(root, "created_at", fi.LastWriteTimeUtc);
                var input = ReadLong(root, "input_tokens");
                var output = ReadLong(root, "output_tokens");
                var cacheRead = ReadLong(root, "cache_read_tokens");

                records.Add(new ParsedRecord("Gemini", sessionId, model, ts, input, output, cacheRead, 0, 0));
            }
            catch
            {
                // Skip malformed line
            }
        }

        return new CachedFileEntry(fi.LastWriteTimeUtc, fi.Length, records, sessionId, title, "Antigravity");
    }

    private static CachedFileEntry ParseGeminiCliSession(FileInfo fi)
    {
        var records = new List<ParsedRecord>();
        var sessionId = Path.GetFileNameWithoutExtension(fi.Name);
        var title = string.Empty;

        try
        {
            using var stream = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            if (root.TryGetProperty("sessionId", out var sidEl) && sidEl.ValueKind == JsonValueKind.String)
            {
                sessionId = sidEl.GetString() ?? sessionId;
            }

            if (root.TryGetProperty("messages", out var msgsEl) && msgsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var msg in msgsEl.EnumerateArray())
                {
                    var type = msg.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
                    if (string.IsNullOrEmpty(title) && type == "user" &&
                        msg.TryGetProperty("content", out var contentEl) &&
                        contentEl.ValueKind == JsonValueKind.String)
                    {
                        title = TruncateTitle(contentEl.GetString());
                    }

                    if (type != "gemini" || !msg.TryGetProperty("tokens", out var tokEl) || tokEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var model = msg.TryGetProperty("model", out var mEl) ? mEl.GetString() ?? "gemini-cli" : "gemini-cli";
                    var ts = ParseTimestamp(msg, "timestamp", fi.LastWriteTimeUtc);
                    var input = ReadLong(tokEl, "input");
                    var output = ReadLong(tokEl, "output");
                    var cached = ReadLong(tokEl, "cached");
                    var thoughts = ReadLong(tokEl, "thoughts");

                    records.Add(new ParsedRecord("Gemini", sessionId, model, ts, input, output, cached, 0, thoughts));
                }
            }
        }
        catch
        {
            // Ignore malformed session json
        }

        return new CachedFileEntry(fi.LastWriteTimeUtc, fi.Length, records, sessionId, title, "Gemini CLI");
    }

    private static ProviderUsageSummary SummarizeProvider(
        string provider,
        string sourcePath,
        List<CachedFileEntry> entries,
        DateTime todayLocal,
        DateTime sevenDaysAgoLocal)
    {
        var allRecords = entries.SelectMany(e => e.Records).ToList();

        var todayRecords = allRecords.Where(r => r.Timestamp.ToLocalTime().Date == todayLocal).ToList();
        var weekRecords = allRecords.Where(r => r.Timestamp.ToLocalTime().Date >= sevenDaysAgoLocal).ToList();

        var byModel = allRecords
            .GroupBy(r => r.Model)
            .Select(g => new ModelUsageBreakdown
            {
                Model = g.Key,
                InputTokens = g.Sum(r => r.InputTokens),
                OutputTokens = g.Sum(r => r.OutputTokens),
                CacheReadTokens = g.Sum(r => r.CacheReadTokens),
                CacheCreationTokens = g.Sum(r => r.CacheCreationTokens),
                Messages = g.Count(),
                EstimatedCostUsd = Math.Round(g.Sum(EstimateCostUsd), 4)
            })
            .OrderByDescending(m => m.TotalTokens)
            .ToList();

        return new ProviderUsageSummary
        {
            Provider = provider,
            DataSourcePath = sourcePath,
            Today = BuildStats(todayRecords),
            Last7Days = BuildStats(weekRecords),
            AllTime = BuildStats(allRecords),
            ByModel = byModel
        };
    }

    private static TokenStats BuildStats(List<ParsedRecord> records) => new()
    {
        InputTokens = records.Sum(r => r.InputTokens),
        OutputTokens = records.Sum(r => r.OutputTokens),
        CacheReadTokens = records.Sum(r => r.CacheReadTokens),
        CacheCreationTokens = records.Sum(r => r.CacheCreationTokens),
        ThinkingTokens = records.Sum(r => r.ThinkingTokens),
        Messages = records.Count,
        Sessions = records.Select(r => r.SessionId).Distinct().Count(),
        EstimatedCostUsd = Math.Round(records.Sum(EstimateCostUsd), 4)
    };

    private static double EstimateCostUsd(ParsedRecord rec)
    {
        var m = rec.Model.ToLowerInvariant();
        double inPerM, outPerM, cacheReadPerM, cacheWritePerM;

        if (rec.Provider == "Claude")
        {
            if (m.Contains("opus"))
            {
                inPerM = 15.0; outPerM = 75.0; cacheReadPerM = 1.5; cacheWritePerM = 18.75;
            }
            else if (m.Contains("haiku"))
            {
                inPerM = 0.80; outPerM = 4.0; cacheReadPerM = 0.08; cacheWritePerM = 1.0;
            }
            else
            {
                inPerM = 3.0; outPerM = 15.0; cacheReadPerM = 0.30; cacheWritePerM = 3.75;
            }
        }
        else
        {
            if (m.Contains("flash") || m.Contains("lite"))
            {
                inPerM = 0.15; outPerM = 0.60; cacheReadPerM = 0.0375; cacheWritePerM = 0.0;
            }
            else
            {
                inPerM = 1.25; outPerM = 5.0; cacheReadPerM = 0.3125; cacheWritePerM = 0.0;
            }
        }

        return (rec.InputTokens * inPerM
              + rec.OutputTokens * outPerM
              + rec.CacheReadTokens * cacheReadPerM
              + rec.CacheCreationTokens * cacheWritePerM) / 1_000_000.0;
    }

    private static long ReadLong(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out var num))
        {
            return num;
        }
        return 0;
    }

    private static DateTimeOffset ParseTimestamp(JsonElement el, string prop, DateTime fallbackUtc)
    {
        if (el.TryGetProperty(prop, out var tsEl) &&
            tsEl.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(tsEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return parsed;
        }
        return new DateTimeOffset(DateTime.SpecifyKind(fallbackUtc, DateTimeKind.Utc));
    }

    private static string FormatClaudeProjectFolder(string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return "Local";
        }

        var parts = folderName.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : folderName;
    }

    private static string ExtractUserRequestTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var start = raw.IndexOf("<USER_REQUEST>", StringComparison.OrdinalIgnoreCase);
        var end = raw.IndexOf("</USER_REQUEST>", StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end > start)
        {
            raw = raw[(start + "<USER_REQUEST>".Length)..end];
        }

        return TruncateTitle(raw);
    }

    private static string TruncateTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length > 52 ? cleaned[..52] + "..." : cleaned;
    }
}
