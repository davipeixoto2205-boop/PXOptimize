using System.ServiceProcess;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Hardware;
using PXOptimize.Monitoring;

namespace PXOptimize.Diagnostics;

public sealed record RepairTool(string Id, string Name, string Description, string Operation, RiskLevel Risk, string Duration, bool NeedsReboot);

/// <summary>Ferramentas de reparo oficiais (SFC, DISM, chkdsk) executadas pelo processo privilegiado com registro e confirmação.</summary>
public sealed class RepairCenter
{
    private readonly IElevationService _elevation;
    private readonly IHistoryStore _history;
    public RepairCenter(IElevationService elevation, IHistoryStore history) { _elevation = elevation; _history = history; }

    public static readonly IReadOnlyList<RepairTool> Tools = new List<RepairTool>
    {
        new("sfc", "Verificador de arquivos do sistema (SFC)", "Verifica e repara arquivos protegidos do Windows (sfc /scannow).", "sfc-scan", RiskLevel.Avancada, "10 a 30 minutos", false),
        new("dism-check", "DISM — verificação rápida", "Informa se a imagem do Windows foi marcada como corrompida (/CheckHealth). Não altera nada.", "dism-checkhealth", RiskLevel.Leitura, "Menos de 1 minuto", false),
        new("dism-scan", "DISM — verificação completa", "Verifica a imagem do Windows em profundidade (/ScanHealth). Não altera nada.", "dism-scanhealth", RiskLevel.Leitura, "5 a 20 minutos", false),
        new("dism-restore", "DISM — reparar imagem", "Repara o repositório de componentes (/RestoreHealth). Pode baixar arquivos pelo Windows Update.", "dism-restorehealth", RiskLevel.Avancada, "10 a 40 minutos", false),
        new("dism-cleanup", "Limpeza de componentes do Windows", "Remove versões antigas de componentes substituídas por atualizações (/StartComponentCleanup). Atualizações já instaladas continuam podendo ser desinstaladas.", "dism-component-cleanup", RiskLevel.Avancada, "5 a 30 minutos", false),
        new("chkdsk", "Verificação de disco online (C:)", "Procura erros no sistema de arquivos sem desmontar a unidade (chkdsk /scan). Não repara automaticamente.", "chkdsk-scan", RiskLevel.Leitura, "1 a 15 minutos", false),
    };

    public async Task<PrivilegedResult> RunAsync(RepairTool tool, CancellationToken ct)
    {
        var cmd = tool.Operation == "chkdsk-scan"
            ? PrivilegedCommand.Create(tool.Operation, ("drive", (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\')))
            : PrivilegedCommand.Create(tool.Operation);
        var r = await _elevation.RunAsync(cmd, ct);
        _history.AddHistory(new HistoryEntry { Category = "Reparo", Action = tool.Name, Details = Truncate(r.Output, 2000), Result = r.Success ? "Concluído" : "Falhou: " + r.Error, Risk = tool.Risk });
        return r;
    }

    private static string Truncate(string s, int n) => s.Length > n ? s[^n..] : s;
}

public sealed record TroubleshootResult(string Area, List<string> Findings, List<string> Suggestions, string? SettingsUri);

/// <summary>Diagnósticos guiados por área, baseados em verificações reais de serviços, dispositivos e eventos.</summary>
public static class Troubleshooters
{
    private static string ServiceState(string name)
    {
        try { using var s = new ServiceController(name); return s.Status == ServiceControllerStatus.Running ? "em execução" : s.Status.ToString(); }
        catch { return "não encontrado"; }
    }

    public static Task<TroubleshootResult> RunAsync(string area) => Task.Run(() =>
    {
        var f = new List<string>(); var s = new List<string>(); string? uri = null;
        switch (area)
        {
            case "audio":
                f.Add($"Serviço Áudio do Windows (Audiosrv): {ServiceState("Audiosrv")}");
                f.Add($"Construtor de Pontos de Extremidade (AudioEndpointBuilder): {ServiceState("AudioEndpointBuilder")}");
                var snd = DeviceCollector.ByClass("MEDIA", "AudioEndpoint");
                f.AddRange(snd.Select(d => $"{d.Name}: {(d.ErrorCode == 0 ? "OK" : d.ErrorText)}"));
                if (snd.Any(d => d.ErrorCode != 0)) s.Add("Há dispositivos de áudio com erro: atualize ou reinstale o driver pelo site do fabricante.");
                s.Add("Confira o dispositivo de saída padrão e o volume no ícone de som da barra de tarefas.");
                uri = "ms-settings:sound"; break;
            case "printer":
                f.Add($"Spooler de impressão: {ServiceState("Spooler")}");
                var pr = DeviceCollector.Printers();
                f.AddRange(pr.Select(p => $"{p.Name}: {p.Status}"));
                if (pr.Any(p => p.Status == "Offline")) s.Add("Há impressoras offline: verifique cabo/Wi-Fi e se a impressora está ligada.");
                if (ServiceState("Spooler") != "em execução") s.Add("O Spooler não está em execução: inicie-o em Serviços do Windows.");
                uri = "ms-settings:printers"; break;
            case "bluetooth":
                f.Add($"Serviço de Suporte Bluetooth (bthserv): {ServiceState("bthserv")}");
                var bt = DeviceCollector.ByClass("Bluetooth");
                f.AddRange(bt.Take(15).Select(d => $"{d.Name}: {(d.ErrorCode == 0 ? "OK" : d.ErrorText)}"));
                if (bt.Count == 0) s.Add("Nenhum adaptador Bluetooth detectado. Verifique se o computador possui Bluetooth e se está habilitado no firmware.");
                uri = "ms-settings:bluetooth"; break;
            case "usb":
                var usb = DeviceCollector.UsbDevices();
                var bad = usb.Where(d => d.ErrorCode != 0 && d.ErrorCode != 45).ToList();
                f.Add($"{usb.Count} dispositivos USB detectados; {bad.Count} com erro.");
                f.AddRange(bad.Select(d => $"{d.Name}: {d.ErrorText}"));
                if (bad.Count > 0) s.Add("Tente outra porta USB (de preferência na traseira do gabinete) e reinstale o driver do dispositivo.");
                s.Add("Em notebooks, desative a suspensão seletiva de USB no plano de energia se dispositivos desconectarem sozinhos.");
                uri = "ms-settings:usb"; break;
            case "apps":
                var crashes = EventReader.AppCrashes(14);
                f.Add($"{crashes.Count} falhas de aplicativos nos últimos 14 dias.");
                f.AddRange(crashes.Take(10).Select(c => $"{c.Time:dd/MM HH:mm} — {c.Message[..Math.Min(160, c.Message.Length)]}"));
                s.Add("Atualize o aplicativo; se persistir, repare/reinstale-o em Configurações > Aplicativos.");
                s.Add("Execute SFC e DISM caso vários aplicativos do Windows falhem.");
                uri = "ms-settings:appsfeatures"; break;
            case "associations":
                foreach (var ext in new[] { ".txt", ".pdf", ".jpg", ".png", ".mp4", ".html", ".zip" })
                {
                    var prog = RegistryUtil.ReadString(Microsoft.Win32.Registry.CurrentUser, $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice", "ProgId");
                    f.Add($"{ext}: {prog ?? "padrão do sistema (sem escolha do usuário)"}");
                }
                s.Add("Para alterar o aplicativo padrão de um tipo de arquivo, use Configurações > Aplicativos > Aplicativos padrão.");
                uri = "ms-settings:defaultapps"; break;
            case "crash":
                var st = EventReader.CriticalStability(30);
                f.Add($"{st.Count(e => e.Source.Contains("BugCheck"))} tela(s) azul(is), {st.Count(e => e.EventId is 41 or 6008)} desligamento(s) inesperado(s) e {st.Count(e => e.Source.Contains("WHEA"))} erro(s) WHEA em 30 dias.");
                f.AddRange(st.Take(10).Select(e => $"{e.Time:dd/MM HH:mm} — {e.Source} {e.EventId}: {e.Explanation}"));
                var dumpDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
                try { if (Directory.Exists(dumpDir)) f.Add($"Arquivos de despejo em {dumpDir}: {Directory.GetFiles(dumpDir, "*.dmp").Length}"); } catch { f.Add("Pasta Minidump: acesso exige administrador."); }
                s.Add("Verifique temperaturas no Monitoramento, atualize drivers de vídeo/chipset e teste a memória (Ferramentas > Diagnóstico de memória).");
                s.Add("Remova overclocks se houver erros WHEA.");
                break;
            case "boot":
                var boot = EventReader.BootPerformance(5);
                if (boot.Count == 0) f.Add("Log de desempenho de inicialização indisponível (pode exigir administrador).");
                f.AddRange(boot.Select(b => $"{b.Time:dd/MM HH:mm} — {b.Message[..Math.Min(200, b.Message.Length)]}"));
                var unexpected = EventReader.Query("System", $"*[System[(EventID=6008 or EventID=41) and TimeCreated[timediff(@SystemTime) <= {EventReader.Ms(30)}]]]", 20);
                f.Add($"{unexpected.Count} desligamentos inesperados em 30 dias.");
                s.Add("Reduza os programas de inicialização e verifique a saúde do disco do sistema.");
                break;
            case "network":
                f.Add($"Cliente DHCP: {ServiceState("Dhcp")}; Cliente DNS: {ServiceState("Dnscache")}; Reconhecimento de rede: {ServiceState("NlaSvc")}");
                foreach (var a in HardwareCollector.CollectAdapters().Where(a => a.Status == "Conectado"))
                    f.Add($"{a.Name} ({a.Type}): IP {a.IPv4Text}, gateway {a.GatewayText}, DNS {a.DnsText}");
                s.Add("Use a página Internet e rede para testes de latência, DNS e reparos.");
                uri = "ms-settings:network-status"; break;
        }
        return new TroubleshootResult(area, f, s, uri);
    });
}

public sealed record UpgradeAdvice(string Component, string Priority, string Justification, string ExpectedBenefit, string Compatibility, string Alternatives);

/// <summary>
/// Analisador de gargalos baseado em regras transparentes sobre dados medidos. Não gera "porcentagem de gargalo":
/// limitações dependem do aplicativo, jogo, resolução e configurações.
/// </summary>
public static class UpgradeAdvisor
{
    public static readonly string[] Activities = { "Jogos", "Edição de vídeo", "Streaming", "Modelagem 3D", "Programação", "Trabalho de escritório", "Uso cotidiano" };

    public static List<UpgradeAdvice> Analyze(SystemSnapshot s, IReadOnlyList<MetricsSample> history, string activity, decimal? budgetBrl)
    {
        var list = new List<UpgradeAdvice>();
        var ramGb = s.Memory.TotalBytes / 1073741824.0;
        var vramGb = s.Gpus.Where(g => g.VramBytes.HasValue).Select(g => g.VramBytes!.Value / 1073741824.0).DefaultIfEmpty(0).Max();
        var dedicated = s.Gpus.Any(g => g.Kind.StartsWith("Dedicada"));
        var sysDisk = s.Disks.FirstOrDefault();
        var anyHdd = s.Disks.Any(d => d.Media == DiskMediaKind.HDD);
        var allHdd = s.Disks.Count > 0 && s.Disks.All(d => d.Media == DiskMediaKind.HDD);
        var cores = s.Cpu.Cores ?? 0;
        var cpuP95 = Percentile(history.Select(h => h.CpuPercent), 0.95);
        var ramP95 = Percentile(history.Select(h => h.RamPercent), 0.95);
        var gpuP95 = Percentile(history.Where(h => h.GpuPercent.HasValue).Select(h => h.GpuPercent!.Value), 0.95);
        var vramUsedMax = history.Where(h => h.VramUsedBytes.HasValue).Select(h => h.VramUsedBytes!.Value / 1073741824.0).DefaultIfEmpty(0).Max();
        var minutes = history.Count > 1 ? (history[^1].Timestamp - history[0].Timestamp).TotalMinutes : 0;
        var dataNote = minutes < 5 ? " (pouco histórico de uso coletado; deixe o monitoramento ativo durante seu uso normal para uma análise mais precisa)" : $" (baseado em {minutes:0} min de monitoramento)";

        var heavy = activity is "Jogos" or "Edição de vídeo" or "Modelagem 3D" or "Streaming";
        var ramTarget = activity switch { "Edição de vídeo" or "Modelagem 3D" => 32, "Jogos" or "Streaming" or "Programação" => 16, _ => 8 };

        if (allHdd || (anyHdd && sysDisk?.Media == DiskMediaKind.HDD))
            list.Add(new UpgradeAdvice("Armazenamento (SSD)", "Alta", "O sistema está em um disco rígido mecânico (HDD). HDDs têm tempo de acesso muito maior que SSDs.",
                "Inicialização do Windows, abertura de programas e carregamentos significativamente mais rápidos.", "Verifique se a placa-mãe tem slot M.2 (NVMe ou SATA) ou use SSD SATA de 2,5\" (cabo SATA e alimentação).",
                "SSD SATA (mais compatível) ou NVMe (mais rápido, exige slot M.2 compatível)."));

        if (ramGb < ramTarget || ramP95 >= 85)
            list.Add(new UpgradeAdvice("Memória RAM", ramGb < 8 || ramP95 >= 90 ? "Alta" : "Média",
                $"Instalado: {ramGb:0.#} GB ({s.Memory.Type}). Uso no percentil 95: {ramP95:0}%{dataNote}. Referência para {activity.ToLowerInvariant()}: {ramTarget} GB.",
                "Menos uso do arquivo de paginação e menos travamentos com muitos programas abertos.",
                $"Mesmo tipo ({s.Memory.Type}). Slots: {s.Memory.SlotsUsed} usados de {s.Memory.SlotsTotal?.ToString() ?? "?"}. Prefira módulos em pares (dual channel) e confira a lista de compatibilidade (QVL) da placa-mãe {s.Board.Product}.",
                "Adicionar um módulo igual ao existente ou substituir por um kit 2x de maior capacidade."));

        if (activity is "Jogos" or "Modelagem 3D" or "Edição de vídeo" or "Streaming")
        {
            if (!dedicated)
                list.Add(new UpgradeAdvice("Placa de vídeo", "Alta", "Apenas vídeo integrado foi identificado (classificação provável pelo modelo).",
                    "Grande ganho em jogos, renderização 3D e codificação de vídeo.", "Verifique slot PCIe x16, potência e conectores da fonte, espaço no gabinete e saídas de vídeo.",
                    "GPUs de entrada com baixo consumo dispensam conector extra de energia."));
            else if (gpuP95 >= 95 && cpuP95 < 70)
                list.Add(new UpgradeAdvice("Placa de vídeo", "Média", $"Durante o uso monitorado a GPU ficou próxima de 100% (P95 {gpuP95:0}%) enquanto a CPU ficou abaixo de 70% (P95 {cpuP95:0}%){dataNote}.",
                    "Este padrão indica que a GPU é o fator limitante nas cargas monitoradas.", $"VRAM atual: {vramGb:0.#} GB. Confira fonte e espaço físico.",
                    "Reduzir resolução/qualidade gráfica ou usar upscaling (DLSS/FSR/XeSS) antes de trocar."));
            if (vramGb > 0 && vramUsedMax >= vramGb * 0.95)
                list.Add(new UpgradeAdvice("VRAM", "Média", $"Uso máximo de VRAM medido: {vramUsedMax:0.#} GB de {vramGb:0.#} GB.", "Evita travadas causadas por falta de memória de vídeo.",
                    "Exige troca de placa de vídeo.", "Reduzir a qualidade de texturas no jogo."));
        }

        if ((cores > 0 && cores < 4 && heavy) || (cpuP95 >= 90 && gpuP95 < 80))
            list.Add(new UpgradeAdvice("Processador", "Média", $"{s.Cpu.Name}: {cores} núcleos. CPU P95 {cpuP95:0}%, GPU P95 {gpuP95:0}%{dataNote}.",
                "Melhor fluidez em tarefas com muitas threads e jogos limitados por CPU.", $"Deve ser compatível com o soquete ({s.Cpu.Socket}) e o chipset; pode exigir atualização de BIOS feita pelo usuário com o utilitário oficial do fabricante.",
                "Verificar se há atualização de BIOS e processadores compatíveis no site do fabricante da placa-mãe."));

        if (list.Count == 0)
            list.Add(new UpgradeAdvice("Nenhum componente prioritário", "—", $"Os dados coletados não mostram limitação clara para {activity.ToLowerInvariant()}{dataNote}.",
                "—", "—", "Mantenha drivers e Windows atualizados. Refaça a análise após usar o PC normalmente com o monitoramento ativo."));

        if (budgetBrl is decimal b && b > 0)
            list.Insert(0, new UpgradeAdvice("Orçamento", "—", $"Orçamento informado: R$ {b:N2}. Priorize os itens de prioridade Alta antes dos de prioridade Média.",
                "—", "O PX Optimize não consulta preços: compare valores atuais em lojas confiáveis.", "Comprar usado exige verificar garantia e procedência."));
        return list;
    }

    private static double Percentile(IEnumerable<double> values, double p)
    {
        var v = values.OrderBy(x => x).ToList();
        if (v.Count == 0) return 0;
        return v[(int)Math.Min(v.Count - 1, Math.Floor(p * v.Count))];
    }
}
