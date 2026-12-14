using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PXOptimize.Core;
using PXOptimize.Diagnostics;
using PXOptimize.Domain;
using PXOptimize.Hardware;
using PXOptimize.Monitoring;

namespace PXOptimize.AI;

public interface IAiProvider
{
    string Name { get; }
    Task<string> CompleteAsync(IReadOnlyList<AiMessage> messages, CancellationToken ct);
}

/// <summary>Provedor compatível com a API de Chat Completions (OpenAI e serviços compatíveis).</summary>
public sealed class OpenAiCompatibleProvider : IAiProvider
{
    private readonly HttpClient _http;
    private readonly string _endpoint, _model;
    public string Name { get; }
    public OpenAiCompatibleProvider(string name, string endpoint, string apiKey, string model)
    {
        Name = name; _endpoint = endpoint; _model = model;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        if (!string.IsNullOrEmpty(apiKey)) _http.DefaultRequestHeaders.Authorization = new("Bearer", apiKey);
    }
    public async Task<string> CompleteAsync(IReadOnlyList<AiMessage> messages, CancellationToken ct)
    {
        var body = new { model = _model, messages = messages.Select(m => new { role = m.Role, content = m.Content }) };
        using var resp = await _http.PostAsJsonAsync(_endpoint, body, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"{Name} respondeu {(int)resp.StatusCode}: {Trim(text)}");
        return JsonNode.Parse(text)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
    }
    internal static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;
}

public sealed class GeminiProvider : IAiProvider
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(120) };
    private readonly string _model;
    public string Name => "Google Gemini";
    public GeminiProvider(string apiKey, string model) { _model = model; _http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey); }
    public async Task<string> CompleteAsync(IReadOnlyList<AiMessage> messages, CancellationToken ct)
    {
        var system = string.Join("\n", messages.Where(m => m.Role == "system").Select(m => m.Content));
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
            ["contents"] = new JsonArray(messages.Where(m => m.Role != "system").Select(m => (JsonNode)new JsonObject
            {
                ["role"] = m.Role == "assistant" ? "model" : "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = m.Content }),
            }).ToArray()),
        };
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(_model)}:generateContent";
        using var resp = await _http.PostAsync(url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Gemini respondeu {(int)resp.StatusCode}: {OpenAiCompatibleProvider.Trim(text)}");
        return JsonNode.Parse(text)?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>() ?? "";
    }
}

public sealed class OllamaProvider : IAiProvider
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly string _endpoint, _model;
    public string Name => "Ollama (local)";
    public OllamaProvider(string endpoint, string model) { _endpoint = string.IsNullOrWhiteSpace(endpoint) ? "http://localhost:11434" : endpoint.TrimEnd('/'); _model = model; }
    public async Task<string> CompleteAsync(IReadOnlyList<AiMessage> messages, CancellationToken ct)
    {
        var body = new { model = _model, stream = false, messages = messages.Select(m => new { role = m.Role, content = m.Content }) };
        using var resp = await _http.PostAsJsonAsync(_endpoint + "/api/chat", body, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Ollama respondeu {(int)resp.StatusCode}: {OpenAiCompatibleProvider.Trim(text)}");
        return JsonNode.Parse(text)?["message"]?["content"]?.GetValue<string>() ?? "";
    }
}

/// <summary>
/// PX AI: assistente que interpreta os dados coletados. Funciona sem IA externa (motor local por regras);
/// com um provedor configurado, envia apenas um resumo técnico sanitizado (sem arquivos pessoais, senhas, tokens ou chaves).
/// A IA não executa comandos: só pode sugerir ações do catálogo, que exigem confirmação na interface.
/// </summary>
public sealed class PxAssistant
{
    private readonly AppSettings _settings;
    private readonly ISecretStore _secrets;
    private readonly IHistoryStore _history;
    private readonly HardwareCollector _hw;
    private readonly MetricsSampler _sampler;
    private static readonly Regex ActionTag = new(@"\[\[acao:([a-z0-9.\-]+)\]\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public PxAssistant(AppSettings settings, ISecretStore secrets, IHistoryStore history, HardwareCollector hw, MetricsSampler sampler)
    {
        _settings = settings; _secrets = secrets; _history = history; _hw = hw; _sampler = sampler;
    }

    public IAiProvider? CreateProvider()
    {
        var model = _settings.AiModel;
        return _settings.AiProvider switch
        {
            "OpenAI" when _secrets.GetSecret("openai") is { Length: > 0 } k => new OpenAiCompatibleProvider("OpenAI", "https://api.openai.com/v1/chat/completions", k, string.IsNullOrWhiteSpace(model) ? "gpt-4o-mini" : model),
            "Gemini" when _secrets.GetSecret("gemini") is { Length: > 0 } k => new GeminiProvider(k, string.IsNullOrWhiteSpace(model) ? "gemini-1.5-flash" : model),
            "Ollama" => new OllamaProvider(_settings.AiEndpoint, string.IsNullOrWhiteSpace(model) ? "llama3.1" : model),
            "Compatível" when Uri.TryCreate(_settings.AiEndpoint, UriKind.Absolute, out var u) && u.Scheme == "https" =>
                new OpenAiCompatibleProvider("Provedor compatível", u.ToString(), _secrets.GetSecret("compatible") ?? "", model),
            _ => null,
        };
    }

    /// <summary>Resumo técnico sanitizado enviado como contexto (sem nome de usuário, nome do computador, MAC, IPs ou caminhos pessoais).</summary>
    public string BuildContext(ScanResult? lastScan)
    {
        var s = _hw.Cached;
        var sb = new StringBuilder();
        if (s != null)
        {
            sb.AppendLine($"Sistema: {s.Os.Caption} {s.Os.DisplayVersion} (build {s.Os.Build}), {(s.Os.IsLaptop == true ? "notebook" : "desktop")}, ligado há {Fmt.Span(s.Os.Uptime)}.");
            sb.AppendLine($"CPU: {s.Cpu.Name}, {s.Cpu.Cores} núcleos/{s.Cpu.Threads} threads.");
            sb.AppendLine($"GPU: {string.Join("; ", s.Gpus.Select(g => $"{g.Name} ({g.Kind}, VRAM {(g.VramBytes.HasValue ? Fmt.Bytes(g.VramBytes.Value) : "?")}, driver {g.DriverVersion} de {g.DriverDate})"))}.");
            sb.AppendLine($"RAM: {Fmt.Bytes(s.Memory.TotalBytes)} {s.Memory.Type} {s.Memory.ConfiguredSpeed} MHz, {s.Memory.SlotsUsed}/{s.Memory.SlotsTotal?.ToString() ?? "?"} slots.");
            sb.AppendLine($"Discos: {string.Join("; ", s.Disks.Select(d => $"{d.Model} {d.KindText} {Fmt.Bytes(d.SizeBytes)} saúde {d.HealthStatus}"))}.");
            sb.AppendLine($"Volumes: {string.Join("; ", s.Volumes.Select(v => $"{v.Letter} {v.FreePercent:0}% livre de {Fmt.Bytes(v.TotalBytes)}"))}.");
            if (s.Battery.Present) sb.AppendLine($"Bateria: {s.Battery.ChargePercent}%, desgaste {(s.Battery.WearPercent.HasValue ? $"{s.Battery.WearPercent:0}%" : "?")}.");
        }
        var cpu = _sampler.Stats(x => x.CpuPercent, TimeSpan.FromMinutes(10));
        var ram = _sampler.Stats(x => x.RamPercent, TimeSpan.FromMinutes(10));
        var gpu = _sampler.Stats(x => x.GpuPercent, TimeSpan.FromMinutes(10));
        if (cpu != null) sb.AppendLine($"Uso nos últimos 10 min — CPU média {cpu.Avg:0}% (máx {cpu.Max:0}%), RAM média {ram?.Avg:0}%{(gpu != null ? $", GPU média {gpu.Avg:0}% (máx {gpu.Max:0}%)" : "")}.");
        var temps = _sampler.Latest?.Temperatures;
        if (temps is { Count: > 0 }) sb.AppendLine("Temperaturas: " + string.Join("; ", temps.Select(t => $"{t.Sensor} {t.Celsius:0} °C ({t.Source})")));
        if (lastScan != null)
        {
            sb.AppendLine($"Última análise ({lastScan.FinishedAt:dd/MM HH:mm}): pontuação {lastScan.Health.Score} ({lastScan.Health.ClassText}).");
            foreach (var i in lastScan.Issues.Take(15)) sb.AppendLine($"- [{i.SeverityText}] {i.Title}: {string.Join(" | ", i.Evidence.Take(2))}");
        }
        return Anonymizer.Apply(sb.ToString());
    }

    private string SystemPrompt(ScanResult? scan) =>
        "Você é o PX AI, especialista em computadores Windows integrado ao PX Optimize. Responda em português do Brasil, de forma clara e prática.\n" +
        "Regras: baseie-se nos dados abaixo; diferencie fatos medidos de suposições; não invente valores; não prometa ganhos de desempenho sem evidência; " +
        "nunca sugira desativar antivírus, firewall, Windows Update ou recursos de recuperação; não peça senhas, chaves ou arquivos pessoais.\n" +
        "Você NÃO executa comandos. Para sugerir uma ação do aplicativo, escreva a etiqueta [[acao:ID]] usando somente estes IDs: " +
        string.Join(", ", ActionCatalog.All.Select(a => $"{a.Id} ({a.Name})")) + ". O usuário confirmará antes de executar.\n\n" +
        "Dados do computador:\n" + (_settings.AiShareHardwareContext ? BuildContext(scan) : "(o usuário optou por não compartilhar dados do computador com o provedor externo)");

    public async Task<AiMessage> AskAsync(string question, IReadOnlyList<AiMessage> conversation, ScanResult? lastScan, CancellationToken ct)
    {
        question = Anonymizer.Apply(question.Trim());
        _history.AddAiMessage(new AiMessage { Role = "user", Content = question });
        var provider = CreateProvider();
        AiMessage answer;
        if (provider == null)
        {
            answer = await LocalEngine.AnswerAsync(question, _hw, _sampler, lastScan, ct);
        }
        else
        {
            var msgs = new List<AiMessage> { new() { Role = "system", Content = SystemPrompt(lastScan) } };
            msgs.AddRange(conversation.Where(m => m.Role != "system").TakeLast(10));
            msgs.Add(new AiMessage { Role = "user", Content = question });
            string text;
            try { text = await provider.CompleteAsync(msgs, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var local = await LocalEngine.AnswerAsync(question, _hw, _sampler, lastScan, ct);
                local.Content = $"⚠ Não foi possível usar {provider.Name}: {ex.Message}\nResposta do motor local:\n\n" + local.Content;
                _history.AddAiMessage(local);
                return local;
            }
            answer = new AiMessage { Role = "assistant", Content = text, Provider = provider.Name };
        }
        // Somente IDs existentes no catálogo são aceitos como sugestões de ação.
        answer.SuggestedActions = ActionTag.Matches(answer.Content).Select(m => m.Groups[1].Value.ToLowerInvariant()).Where(id => ActionCatalog.Find(id) != null).Distinct().ToList();
        answer.Content = ActionTag.Replace(answer.Content, m => ActionCatalog.Find(m.Groups[1].Value) is { } a ? $"«{a.Name}»" : "");
        _history.AddAiMessage(answer);
        return answer;
    }
}

/// <summary>Motor local (sem IA externa): interpreta a pergunta por palavras-chave e responde com os dados medidos.</summary>
public static class LocalEngine
{
    public static async Task<AiMessage> AnswerAsync(string q, HardwareCollector hw, MetricsSampler sampler, ScanResult? scan, CancellationToken ct)
    {
        var s = await hw.GetSnapshotAsync(false, ct);
        var lower = q.ToLowerInvariant();
        var sb = new StringBuilder();
        var actions = new List<string>();
        var procs = new ProcessMonitor();
        procs.Snapshot(false);
        await Task.Delay(1000, ct);
        var p = procs.Snapshot(true).Where(x => x.Pid > 4).ToList();
        var last = sampler.Latest ?? sampler.Sample();
        bool Has(params string[] k) => k.Any(lower.Contains);

        if (Has("lento", "lentidão", "devagar", "travando", "trava", "lag"))
        {
            sb.AppendLine("Analisei os dados atuais do seu computador:");
            sb.AppendLine($"• CPU em {last.CpuPercent:0}% e RAM em {last.RamPercent:0}% ({Fmt.Bytes(last.RamUsedBytes)} de {Fmt.Bytes(last.RamTotalBytes)}).");
            sb.AppendLine("• Maiores consumidores de CPU: " + string.Join(", ", p.OrderByDescending(x => x.CpuPercent).Take(3).Select(x => $"{x.Name} ({x.CpuPercent:0}%)")));
            sb.AppendLine("• Maiores consumidores de memória: " + string.Join(", ", p.OrderByDescending(x => x.PrivateBytes).Take(3).Select(x => $"{x.Name} ({Fmt.Bytes(x.PrivateBytes)})")));
            var sys = s.Volumes.FirstOrDefault(v => v.IsSystem);
            if (sys != null) sb.AppendLine($"• Unidade do sistema com {sys.FreePercent:0}% livre.");
            if (s.Disks.Any(d => d.Media == DiskMediaKind.HDD)) sb.AppendLine("• Há disco rígido mecânico (HDD): se o Windows estiver nele, essa é uma causa comum de lentidão.");
            if (last.Temperatures.Count > 0) sb.AppendLine($"• Maior temperatura lida: {last.Temperatures.Max(t => t.Celsius):0} °C.");
            if (scan != null) sb.AppendLine($"• Última análise: {scan.Issues.Count} item(ns) encontrados, pontuação {scan.Health.Score}.");
            sb.AppendLine("\nSugestões: feche programas pesados que não está usando, revise a inicialização e mantenha ao menos 15% de espaço livre.");
            actions.AddRange(new[] { "processes.open", "startup.open", "clean.open" });
        }
        else if (Has("temperatura", "esquent", "quente", "superaquec", "desligando sozinho", "desliga sozinho"))
        {
            if (last.Temperatures.Count == 0)
                sb.AppendLine("Este computador não expõe sensores de temperatura acessíveis sem drivers adicionais. Não vou estimar valores. Ferramentas do fabricante da placa-mãe ou da GPU podem mostrar as temperaturas.");
            else foreach (var t in last.Temperatures) sb.AppendLine($"• {t.Sensor}: {t.Celsius:0} °C (fonte: {t.Source}).");
            var ev = EventReader.CriticalStability(30);
            var unexpected = ev.Count(e => e.EventId is 41 or 6008);
            if (unexpected > 0) sb.AppendLine($"• Registrei {unexpected} desligamento(s) inesperado(s) nos últimos 30 dias. Causas comuns: superaquecimento, fonte de alimentação ou travamentos.");
            sb.AppendLine("\nReferências gerais: CPUs e GPUs modernas costumam operar até 80–90 °C sob carga; o limite exato depende do modelo (consulte o fabricante). Limpe poeira e verifique as ventoinhas.");
        }
        else if (Has("memória", "memoria", "ram"))
        {
            sb.AppendLine($"Memória: {Fmt.Bytes(last.RamUsedBytes)} em uso de {Fmt.Bytes(last.RamTotalBytes)} ({last.RamPercent:0}%). Comprometida: {Fmt.Bytes(last.CommitUsedBytes)} de {Fmt.Bytes(last.CommitLimitBytes)}.");
            sb.AppendLine("Programas que mais usam memória agora:");
            foreach (var x in p.OrderByDescending(x => x.PrivateBytes).Take(6)) sb.AppendLine($"• {x.Name}: {Fmt.Bytes(x.PrivateBytes)}");
            sb.AppendLine($"Instalado: {Fmt.Bytes(s.Memory.TotalBytes)} {s.Memory.Type}, {s.Memory.SlotsUsed} de {s.Memory.SlotsTotal?.ToString() ?? "?"} slots usados.");
            actions.Add("processes.open");
        }
        else if (Has("ssd", "hd ", "disco", "armazenamento", "hdd"))
        {
            foreach (var d in s.Disks)
                sb.AppendLine($"• {d.Model} ({d.KindText}, {Fmt.Bytes(d.SizeBytes)}): saúde {d.HealthStatus}, estado {d.OperationalStatus}{(d.WearPercent.HasValue ? $", desgaste {d.WearPercent}%" : "")}{(d.TemperatureC.HasValue ? $", {d.TemperatureC} °C" : "")}.");
            sb.AppendLine("Se algum disco mostrar 'Aviso' ou 'Não íntegro', faça backup imediatamente.");
            actions.Add("storage.open");
        }
        else if (Has("inicia", "boot", "ligar", "demora para iniciar"))
        {
            sb.AppendLine($"Tempo do último boot: {Benchmarks()}");
            sb.AppendLine("Programas de inicialização afetam o tempo até a área de trabalho ficar utilizável. Revise a lista na página Inicialização.");
            if (s.Disks.Any(d => d.Media == DiskMediaKind.HDD)) sb.AppendLine("Há HDD no sistema: migrar o Windows para um SSD é a melhoria mais significativa para o tempo de inicialização.");
            actions.Add("startup.open");
        }
        else if (Has("tela azul", "bsod", "blue screen"))
        {
            var ev = EventReader.CriticalStability(60).Where(e => e.Source.Contains("BugCheck")).ToList();
            sb.AppendLine(ev.Count == 0 ? "Não encontrei telas azuis registradas nos últimos 60 dias." : $"Encontrei {ev.Count} tela(s) azul(is) nos últimos 60 dias:");
            foreach (var e in ev.Take(5)) sb.AppendLine($"• {e.Time:dd/MM/yyyy HH:mm}: {e.Message[..Math.Min(200, e.Message.Length)]}");
            sb.AppendLine("Passos: atualize drivers (vídeo, chipset, rede), execute SFC/DISM, teste a memória RAM e remova overclocks.");
            actions.AddRange(new[] { "repair.sfc", "drivers.open" });
        }
        else if (Has("internet", "rede", "wi-fi", "wifi", "ping", "conexão", "conexao"))
        {
            foreach (var a in s.Adapters.Where(a => a.Status == "Conectado")) sb.AppendLine($"• {a.Name} ({a.Type}, {a.SpeedMbps} Mbps): gateway {a.GatewayText}, DNS {a.DnsText}.");
            sb.AppendLine("Use a página Internet e rede para medir latência, perda de pacotes e estabilidade. Wi-Fi fraco e interferência são as causas mais comuns de instabilidade.");
            actions.AddRange(new[] { "network.open", "dns.flush" });
        }
        else if (Has("upgrade", "melhorar primeiro", "trocar", "placa de vídeo", "comprar", "componente"))
        {
            var advice = UpgradeAdvisor.Analyze(s, sampler.History(TimeSpan.FromHours(1)), Has("jog", "fortnite", "fps") ? "Jogos" : "Uso cotidiano", null);
            foreach (var a in advice) sb.AppendLine($"• {a.Component} (prioridade {a.Priority}): {a.Justification}");
        }
        else if (Has("jogo", "fps", "fortnite", "game"))
        {
            sb.AppendLine($"GPU: {string.Join(", ", s.Gpus.Select(g => $"{g.Name} ({g.Kind})"))}. CPU: {s.Cpu.Name}. RAM: {Fmt.Bytes(s.Memory.TotalBytes)}.");
            sb.AppendLine("Dicas verificáveis: atualize o driver de vídeo pelo site oficial, use o Modo Gamer (plano de energia e prioridade do jogo), feche programas pesados e ajuste a qualidade gráfica do jogo. O ganho real só pode ser confirmado medindo antes e depois.");
            actions.Add("drivers.open");
        }
        else
        {
            sb.AppendLine("Posso ajudar com lentidão, temperaturas, memória, discos, inicialização, telas azuis, internet, jogos e upgrades. ");
            sb.AppendLine($"Resumo atual: CPU {last.CpuPercent:0}%, RAM {last.RamPercent:0}%, {last.ProcessCount} processos.");
            if (scan != null) sb.AppendLine($"Última análise: pontuação {scan.Health.Score} ({scan.Health.ClassText}), {scan.Issues.Count} item(ns).");
            sb.AppendLine("Para respostas em linguagem livre, configure um provedor de IA (OpenAI, Gemini ou Ollama local) em Configurações.");
        }
        return new AiMessage { Role = "assistant", Content = sb.ToString().TrimEnd(), Provider = "Motor local", SuggestedActions = actions.Distinct().ToList() };

        static string Benchmarks() => PXOptimize.Benchmarks.BenchmarkRunner.LastBootDuration();
    }
}
