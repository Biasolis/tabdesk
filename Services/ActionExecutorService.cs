using System.Diagnostics;
using System.Runtime.InteropServices;
using TabDeck.Models;

namespace TabDeck.Services;

/// <summary>
/// Executes Deck button actions on the Windows host.
/// </summary>
public sealed class ActionExecutorService
{
    private readonly KeyboardMacroService _keyboard;
    private readonly WindowsAudioService _audio;

    public ActionExecutorService(KeyboardMacroService keyboard, WindowsAudioService audio)
    {
        _keyboard = keyboard;
        _audio = audio;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    public async Task<ActionExecutionResult> ExecuteAsync(DeckAction action, CancellationToken ct = default)
    {
        var type = (action.Type ?? string.Empty).Trim().ToLowerInvariant();
        var target = (action.Target ?? string.Empty).Trim();

        try
        {
            switch (type)
            {
                case "hotkey":
                    _keyboard.SendHotkey(target);
                    return Ok($"Atalho executado: {target}");

                case "text":
                    _keyboard.TypeText(action.Target ?? string.Empty);
                    return Ok("Texto digitado.");

                case "media":
                    var audio = _audio.SendMediaCommand(target);
                    return Ok($"Mídia '{target}' executada (Vol {audio.Volume}%{(audio.IsMuted ? ", Mudo" : "")}).");

                case "url":
                    if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) ||
                        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    {
                        return Fail("URL inválida. Use http:// ou https://.");
                    }

                    Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
                    return Ok($"URL aberta: {uri.Host}");

                case "app":
                    if (string.IsNullOrWhiteSpace(target))
                    {
                        return Fail("Caminho/comando do aplicativo está vazio.");
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = target,
                        Arguments = action.Arguments ?? string.Empty,
                        UseShellExecute = true
                    };
                    if (!string.IsNullOrWhiteSpace(action.WorkingDirectory) && Directory.Exists(action.WorkingDirectory))
                    {
                        psi.WorkingDirectory = action.WorkingDirectory;
                    }

                    Process.Start(psi);
                    return Ok($"Aplicativo iniciado: {target}");

                case "script":
                    return await RunPowerShellScriptAsync(target, action.WorkingDirectory, action.RunHidden, ct);

                case "system":
                    return ExecuteSystemCommand(target);

                case "page":
                    return new ActionExecutionResult
                    {
                        Success = true,
                        Message = $"Página alterada.",
                        NavigateToPageId = target
                    };

                default:
                    return Fail($"Tipo de ação desconhecido: {action.Type}");
            }
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private ActionExecutionResult ExecuteSystemCommand(string target)
    {
        switch (target.Trim().ToLowerInvariant())
        {
            case "lock":
                LockWorkStation();
                return Ok("Estação de trabalho bloqueada.");

            case "explorer":
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                return Ok("Windows Explorer aberto.");

            case "settings":
                Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true });
                return Ok("Configurações do Windows abertas.");

            case "taskmgr":
                Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
                return Ok("Gerenciador de Tarefas aberto.");

            case "sleep":
                Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return Ok("Modo suspensão acionado.");

            default:
                return Fail($"Comando de sistema desconhecido: {target}");
        }
    }

    private static async Task<ActionExecutionResult> RunPowerShellScriptAsync(
        string script,
        string? workingDirectory,
        bool runHidden,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return Fail("Script vazio.");
        }

        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = !runHidden,
            CreateNoWindow = runHidden,
            RedirectStandardOutput = runHidden,
            RedirectStandardError = runHidden
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return Fail("Não foi possível iniciar o PowerShell.");
        }

        if (!runHidden)
        {
            return Ok("Script iniciado em nova janela.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        await proc.WaitForExitAsync(timeoutCts.Token);
        var stdout = (await stdoutTask).Trim();
        var stderr = (await stderrTask).Trim();

        if (proc.ExitCode != 0 && !string.IsNullOrEmpty(stderr))
        {
            return new ActionExecutionResult
            {
                Success = false,
                Message = $"Script retornou código {proc.ExitCode}.",
                Output = stderr
            };
        }

        var output = string.IsNullOrEmpty(stdout) ? stderr : stdout;
        if (output.Length > 300)
        {
            output = output[..300] + "...";
        }

        return new ActionExecutionResult
        {
            Success = true,
            Message = string.IsNullOrEmpty(output) ? "Script executado com sucesso." : output,
            Output = output
        };
    }

    private static ActionExecutionResult Ok(string message) => new() { Success = true, Message = message };
    private static ActionExecutionResult Fail(string message) => new() { Success = false, Message = message };
}
