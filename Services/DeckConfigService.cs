using System.Text.Json;
using TabDeck.Models;

namespace TabDeck.Services;

/// <summary>
/// Persists and manages Deck pages and button layouts in deck-config.json.
/// </summary>
public sealed class DeckConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _configPath;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private DeckConfig _cachedConfig;

    public DeckConfigService(IHostEnvironment env)
    {
        _configPath = Path.Combine(env.ContentRootPath, "deck-config.json");
        _cachedConfig = LoadOrCreateDefault();
    }

    public async Task<DeckConfig> GetConfigAsync()
    {
        await _mutex.WaitAsync();
        try
        {
            return _cachedConfig;
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<DeckConfig> SaveConfigAsync(DeckConfig config)
    {
        if (config.Pages.Count == 0)
        {
            throw new ArgumentException("O deck precisa ter pelo menos uma página.");
        }

        foreach (var page in config.Pages)
        {
            page.Id = string.IsNullOrWhiteSpace(page.Id) ? Guid.NewGuid().ToString("N")[..8] : page.Id.Trim();
            page.Columns = Math.Clamp(page.Columns, 2, 8);
            page.Rows = Math.Clamp(page.Rows, 1, 6);
            foreach (var btn in page.Buttons)
            {
                btn.Id = string.IsNullOrWhiteSpace(btn.Id) ? Guid.NewGuid().ToString("N")[..8] : btn.Id.Trim();
                btn.ColSpan = Math.Clamp(btn.ColSpan, 1, page.Columns);
                btn.RowSpan = Math.Clamp(btn.RowSpan, 1, page.Rows);
            }
        }

        await _mutex.WaitAsync();
        try
        {
            var json = JsonSerializer.Serialize(config, JsonOptions);
            await File.WriteAllTextAsync(_configPath, json);
            _cachedConfig = config;
            return _cachedConfig;
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<DeckButton?> FindButtonAsync(string buttonId)
    {
        await _mutex.WaitAsync();
        try
        {
            return _cachedConfig.Pages
                .SelectMany(p => p.Buttons)
                .FirstOrDefault(b => string.Equals(b.Id, buttonId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _mutex.Release();
        }
    }

    private DeckConfig LoadOrCreateDefault()
    {
        if (File.Exists(_configPath))
        {
            try
            {
                var json = File.ReadAllText(_configPath);
                var parsed = JsonSerializer.Deserialize<DeckConfig>(json, JsonOptions);
                if (parsed is { Pages.Count: > 0 })
                {
                    return parsed;
                }
            }
            catch
            {
                // Fall back to default layout if corrupted
            }
        }

        var defaults = CreateDefaultConfig();
        var serialized = JsonSerializer.Serialize(defaults, JsonOptions);
        File.WriteAllText(_configPath, serialized);
        return defaults;
    }

    private static DeckConfig CreateDefaultConfig() => new()
    {
        Title = "TabDeck",
        Pages =
        [
            new DeckPage
            {
                Id = "geral",
                Name = "Geral",
                Icon = "layout-grid",
                Columns = 5,
                Rows = 3,
                Buttons =
                [
                    Btn("term", "Terminal", "PowerShell", "terminal", "#0ea5e9", "app", "powershell.exe"),
                    Btn("vscode", "VS Code", "Editor", "code-2", "#2563eb", "app", "code"),
                    Btn("browser", "Navegador", "Abrir Web", "globe", "#14b8a6", "url", "https://www.google.com"),
                    Btn("shot", "Print Tela", "WIN+SHIFT+S", "camera", "#8b5cf6", "hotkey", "WIN+SHIFT+S"),
                    Btn("desk", "Desktop", "WIN+D", "monitor", "#6366f1", "hotkey", "WIN+D"),

                    Btn("copy", "Copiar", "CTRL+C", "copy", "#3b82f6", "hotkey", "CTRL+C"),
                    Btn("paste", "Colar", "CTRL+V", "clipboard-paste", "#3b82f6", "hotkey", "CTRL+V"),
                    Btn("undo", "Desfazer", "CTRL+Z", "undo-2", "#64748b", "hotkey", "CTRL+Z"),
                    Btn("alttab", "Trocar App", "ALT+TAB", "arrow-left-right", "#06b6d4", "hotkey", "ALT+TAB"),
                    Btn("taskmgr", "Task Mgr", "CTRL+SHIFT+ESC", "activity", "#f59e0b", "hotkey", "CTRL+SHIFT+ESC"),

                    Btn("prev", "Anterior", "Mídia", "skip-back", "#10b981", "media", "prev"),
                    Btn("play", "Play / Pause", "Mídia", "play", "#10b981", "media", "playpause"),
                    Btn("next", "Próxima", "Mídia", "skip-forward", "#10b981", "media", "next"),
                    Btn("mute", "Mudo", "Áudio", "volume-x", "#ef4444", "media", "mute"),
                    Btn("lock", "Bloquear PC", "Win+L", "lock", "#dc2626", "system", "lock")
                ]
            },
            new DeckPage
            {
                Id = "dev-ai",
                Name = "Dev & IA",
                Icon = "bot",
                Columns = 5,
                Rows = 3,
                Buttons =
                [
                    Btn("claude-web", "Claude Web", "claude.ai", "bot", "#d97706", "url", "https://claude.ai"),
                    Btn("gemini-web", "Gemini Web", "gemini.google", "sparkles", "#2563eb", "url", "https://gemini.google.com"),
                    Btn("github", "GitHub", "Repositórios", "github", "#334155", "url", "https://github.com"),
                    Btn("claude-cli", "Claude CLI", "Nova janela", "zap", "#ea580c", "app", "powershell.exe", "-NoExit -Command claude"),
                    Btn("agy-cli", "Antigravity", "agy CLI", "rocket", "#7c3aed", "app", "powershell.exe", "-NoExit -Command agy"),

                    Btn("vsc-palette", "Paleta VSC", "CTRL+SHIFT+P", "command", "#0284c7", "hotkey", "CTRL+SHIFT+P"),
                    Btn("vsc-term", "Term VSC", "CTRL+`", "square-terminal", "#0284c7", "hotkey", "CTRL+`"),
                    Btn("vsc-fmt", "Formatar", "SHIFT+ALT+F", "wand-2", "#0ea5e9", "hotkey", "SHIFT+ALT+F"),
                    Btn("save-all", "Salvar Tudo", "CTRL+K, CTRL+S", "save", "#0d9488", "hotkey", "CTRL+K, CTRL+S"),
                    Btn("flush-dns", "Limpar DNS", "ipconfig", "trash-2", "#6366f1", "script", "ipconfig /flushdns"),

                    Btn("ip-info", "Ver IP LAN", "PowerShell", "wifi", "#0891b2", "script", "(Get-NetIPAddress -AddressFamily IPv4 | Where-Object {$_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*'} | Select-Object -First 3 -ExpandProperty IPAddress) -join ', '"),
                    Btn("explorer", "Explorer", "WIN+E", "folder", "#ca8a04", "hotkey", "WIN+E"),
                    Btn("calc", "Calculadora", "calc.exe", "calculator", "#475569", "app", "calc.exe"),
                    Btn("notepad", "Bloco Notas", "notepad.exe", "file-text", "#475569", "app", "notepad.exe"),
                    Btn("settings", "Config Win", "WIN+I", "settings", "#64748b", "hotkey", "WIN+I")
                ]
            }
        ]
    };

    private static DeckButton Btn(
        string id,
        string label,
        string subtitle,
        string icon,
        string color,
        string actionType,
        string target,
        string? args = null) => new()
    {
        Id = id,
        Label = label,
        Subtitle = subtitle,
        Icon = icon,
        Color = color,
        Action = new DeckAction
        {
            Type = actionType,
            Target = target,
            Arguments = args,
            RunHidden = actionType == "script"
        }
    };
}
