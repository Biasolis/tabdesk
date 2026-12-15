# TabDeck

Stream Deck web em **C# (ASP.NET Core + SignalR)** feito para rodar no Windows e ser acessado pelo navegador do **Samsung Galaxy Tab A7** (como PWA em tela cheia) via IP da rede local.

## Recursos

- **Deck de Automação**: páginas personalizáveis com botões de atalhos de teclado (`hotkey`), digitação de texto (`text`), abertura de apps (`app`), URLs (`url`), scripts PowerShell (`script`), mídia (`media`), comandos do sistema (`system`) e troca de página (`page`).
- **Controle de Áudio & Mídia em Tempo Real**: slider de volume mestre do Windows (via NAudio / Core Audio), botão de mudo sincronizado e controles `Anterior`, `Play/Pause`, `Próxima`.
- **Dashboard Claude & Gemini (Local)**: lê automaticamente os logs locais de `~/.claude/projects` e `~/.gemini/antigravity-cli/brain` (e `~/.gemini/tmp`), exibindo tokens de hoje, 7 dias, total, breakdown por modelo, gráfico de 14 dias e sessões recentes.
- **Telemetria do PC**: CPU %, RAM, Disco C:, uptime e janela em foco atualizados ao vivo via SignalR.
- **Editor Visual no Navegador**: adicione, edite, reordene e teste botões e páginas diretamente pelo tablet (salvo em `deck-config.json`).

## Como executar

1. Execute [start-tabdeck.bat](file:///C:/Users/leona/TabDeck/start-tabdeck.bat) (ou [start-tabdeck-hidden.vbs](file:///C:/Users/leona/TabDeck/start-tabdeck-hidden.vbs) para iniciar em segundo plano) ou rode no terminal:
   ```powershell
   cd C:\Users\leona\TabDeck
   dotnet run
   ```
2. Se o tablet não conseguir conectar pelo IP da LAN, libere a porta `5077` no Firewall do Windows (PowerShell como Administrador):
   ```powershell
   New-NetFirewallRule -DisplayName "TabDeck Server" -Direction Inbound -Protocol TCP -LocalPort 5077 -Action Allow
   ```
3. No **Galaxy Tab A7**, abra o Chrome/Samsung Internet e acesse o endereço exibido no terminal (por exemplo `http://192.168.0.177:5077`), depois toque em **⋮ -> Adicionar à tela inicial** para usar em tela cheia como app.

## Apoie o projeto

Se o TabDeck foi útil para você, considere um café:

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-biasolileonardo-orange?logo=buy-me-a-coffee)](https://buymeacoffee.com/biasolileonardo)

---

## Configuração opcional

Em `appsettings.json`:
- `Server:Port`: porta HTTP (padrão `5077`).
- `Security:Pin`: defina um PIN numérico/texto se quiser exigir senha na rede Wi-Fi.
