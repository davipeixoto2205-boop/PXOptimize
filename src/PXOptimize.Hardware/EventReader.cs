using System.Diagnostics.Eventing.Reader;
using PXOptimize.Domain;

namespace PXOptimize.Hardware;

/// <summary>Leitura do Visualizador de Eventos com explicações em linguagem simples para eventos conhecidos.</summary>
public static class EventReader
{
    public static List<EventEntry> Query(string log, string xpath, int max = 200)
    {
        var list = new List<EventEntry>();
        try
        {
            var q = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(q);
            for (var i = 0; i < max; i++)
            {
                using var ev = reader.ReadEvent();
                if (ev == null) break;
                string msg;
                try { msg = ev.FormatDescription() ?? ""; } catch { msg = ""; }
                if (msg.Length > 600) msg = msg[..600] + "…";
                var e = new EventEntry
                {
                    Time = ev.TimeCreated ?? DateTime.MinValue,
                    Log = log,
                    Source = ev.ProviderName ?? "",
                    EventId = ev.Id,
                    Level = ev.Level switch { 1 => "Crítico", 2 => "Erro", 3 => "Aviso", 4 => "Informação", _ => ev.LevelDisplayName ?? "" },
                    Message = msg.Replace("\r", " ").Replace("\n", " ").Trim(),
                };
                e.Explanation = Explain(e.Source, e.EventId, msg);
                list.Add(e);
            }
        }
        catch (EventLogNotFoundException) { }
        catch (UnauthorizedAccessException) { }
        catch (EventLogException) { }
        return list;
    }

    public static string Ms(int days) => (days * 86400000L).ToString();

    /// <summary>Eventos críticos e erros relevantes do log Sistema nos últimos dias.</summary>
    public static List<EventEntry> SystemProblems(int days = 7, int max = 300) =>
        Query("System", $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {Ms(days)}]]]", max);

    public static List<EventEntry> AppCrashes(int days = 7, int max = 300) =>
        Query("Application", $"*[System[(EventID=1000 or EventID=1002 or EventID=1026) and TimeCreated[timediff(@SystemTime) <= {Ms(days)}]]]", max);

    public static List<EventEntry> CriticalStability(int days = 7) =>
        Query("System", $"*[System[(EventID=41 or EventID=6008 or EventID=1001 or EventID=18 or EventID=19 or EventID=17 or EventID=7 or EventID=51 or EventID=153) and TimeCreated[timediff(@SystemTime) <= {Ms(days)}]]]", 200)
            .Where(e => IsCriticalStability(e)).ToList();

    public static bool IsCriticalStability(EventEntry e) =>
        (e.EventId == 41 && e.Source.Contains("Kernel-Power")) ||
        (e.EventId == 6008 && e.Source.Equals("EventLog", StringComparison.OrdinalIgnoreCase)) ||
        (e.EventId == 1001 && e.Source.Contains("BugCheck", StringComparison.OrdinalIgnoreCase)) ||
        (e.Source.Contains("WHEA", StringComparison.OrdinalIgnoreCase) && e.EventId is 17 or 18 or 19) ||
        (e.EventId is 7 or 51 or 153 && (e.Source.Contains("disk", StringComparison.OrdinalIgnoreCase) || e.Source.Contains("stor", StringComparison.OrdinalIgnoreCase) || e.Source.Contains("nvme", StringComparison.OrdinalIgnoreCase)));

    public static List<EventEntry> UpdateFailures(int days = 30) =>
        Query("System", $"*[System[Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and (Level=2) and TimeCreated[timediff(@SystemTime) <= {Ms(days)}]]]", 50);

    public static List<EventEntry> BootPerformance(int max = 10) =>
        Query("Microsoft-Windows-Diagnostics-Performance/Operational", "*[System[(EventID=100)]]", max);

    public static string Explain(string source, int id, string message)
    {
        if (source.Contains("Kernel-Power") && id == 41)
            return "O computador reiniciou sem desligar corretamente: queda de energia, travamento, botão de energia pressionado ou falha de hardware/fonte. Se for frequente, verifique temperaturas e a fonte.";
        if (id == 6008) return "Desligamento inesperado registrado na inicialização seguinte.";
        if (source.Contains("BugCheck") && id == 1001) return "Tela azul (BSOD). O código de parada indica a causa provável; drivers e memória RAM são causas comuns. Arquivos de despejo ficam em C:\\Windows\\Minidump.";
        if (source.Contains("WHEA"))
            return id == 19 ? "Erro de hardware corrigido automaticamente (WHEA). Ocorrências isoladas são comuns; muitas podem indicar instabilidade (overclock, temperatura ou PCIe)."
                : "Erro de hardware fatal reportado pelo processador ou barramento (WHEA). Verifique temperaturas, overclock, memória e atualizações de BIOS pelo site do fabricante.";
        if (id == 7 && source.Contains("disk", StringComparison.OrdinalIgnoreCase)) return "Bloco defeituoso detectado no disco. Faça backup e verifique a saúde do disco (SMART).";
        if (id == 51) return "Erro de paginação/E/S no disco. Pode indicar cabo, porta ou disco com problemas.";
        if (id == 153) return "Uma operação de E/S no disco foi repetida. Ocorrências frequentes indicam problema de conexão ou de disco.";
        if (id == 7045) return "Um novo serviço foi instalado no sistema. Verifique se reconhece o programa que o instalou.";
        if (source == "Application Error" && id == 1000) return "Um aplicativo travou e foi encerrado. Reinstalar ou atualizar o aplicativo costuma resolver falhas recorrentes.";
        if (source == "Application Hang" && id == 1002) return "Um aplicativo parou de responder e foi fechado.";
        if (id == 1026) return "Um aplicativo .NET terminou com exceção não tratada.";
        if (source.Contains("WindowsUpdateClient")) return "Falha na instalação de uma atualização. Tente novamente pelo Windows Update; se persistir, use DISM e SFC na Central de reparo.";
        if (source.Contains("Service Control Manager") && id is 7000 or 7001 or 7009 or 7011 or 7023 or 7031 or 7034) return "Um serviço falhou ao iniciar ou parou inesperadamente.";
        if (source.Contains("DistributedCOM")) return "Aviso de permissões DCOM. Normalmente inofensivo e comum em Windows saudáveis.";
        if (source.Contains("disk") || source.Contains("Ntfs")) return "Evento relacionado ao sistema de arquivos ou disco.";
        return "";
    }
}
