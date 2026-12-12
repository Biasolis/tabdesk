using System.Text.Json.Serialization;

namespace TabDeck.Models;

public sealed class DeckConfig
{
    public string Title { get; set; } = "TabDeck";
    public List<DeckPage> Pages { get; set; } = [];
}

public sealed class DeckPage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Nova Página";
    public string Icon { get; set; } = "layers";
    public int Columns { get; set; } = 5;
    public int Rows { get; set; } = 3;
    public List<DeckButton> Buttons { get; set; } = [];
}

public sealed class DeckButton
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "Botão";
    public string? Subtitle { get; set; }
    public string Icon { get; set; } = "zap";
    public string Color { get; set; } = "#2563eb";
    public int ColSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;
    public DeckAction Action { get; set; } = new();
}

public sealed class DeckAction
{
    /// <summary>
    /// hotkey | text | app | url | script | media | system | page
    /// </summary>
    public string Type { get; set; } = "hotkey";
    public string Target { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public bool RunHidden { get; set; } = true;
}

public sealed class ActionExecutionResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? Output { get; set; }
    public string? NavigateToPageId { get; set; }
}
