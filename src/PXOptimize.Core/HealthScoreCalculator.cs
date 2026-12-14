using PXOptimize.Domain;

namespace PXOptimize.Core;

/// <summary>Entradas observadas para o cálculo da pontuação. Valores nulos = não verificados (fator excluído da média).</summary>
public sealed class HealthInputs
{
    public double? SystemDriveFreePercent { get; set; }
    public string? WorstDiskHealth { get; set; } // "Healthy", "Warning", "Unhealthy"
    public double? RamPercent { get; set; }
    public double? CpuPercent { get; set; }
    public bool? DefenderRealtime { get; set; }
    public bool? ThirdPartyAvActive { get; set; }
    public bool? FirewallAllOn { get; set; }
    public bool? UacEnabled { get; set; }
    public int? CriticalEventsLast7Days { get; set; }
    public int? DevicesWithErrors { get; set; }
    public double? MaxTemperatureC { get; set; }
}

/// <summary>
/// Pontuação de saúde transparente: cada fator tem pontuação máxima e explicação.
/// Fatores não verificados são excluídos (não reduzem a nota). A nota é normalizada para 0–100.
/// </summary>
public static class HealthScoreCalculator
{
    public static HealthScore Calculate(HealthInputs i)
    {
        var f = new List<HealthFactor>();

        f.Add(i.SystemDriveFreePercent is double free
            ? Factor("Espaço livre na unidade do sistema", 20, free >= 20 ? 20 : free >= 10 ? 12 : free >= 5 ? 6 : 0,
                $"{free:0.#}% livre. 20 pts com ≥ 20%, 12 com ≥ 10%, 6 com ≥ 5%, 0 abaixo de 5%.")
            : NotEvaluated("Espaço livre na unidade do sistema", 20));

        f.Add(i.WorstDiskHealth switch
        {
            "Healthy" => Factor("Saúde dos discos", 20, 20, "Todos os discos informam estado íntegro."),
            "Warning" => Factor("Saúde dos discos", 20, 8, "Ao menos um disco informa estado de aviso."),
            "Unhealthy" => Factor("Saúde dos discos", 20, 0, "Ao menos um disco informa estado não íntegro. Faça backup."),
            _ => NotEvaluated("Saúde dos discos", 20)
        });

        f.Add(i.RamPercent is double ram
            ? Factor("Uso de memória RAM", 15, ram < 80 ? 15 : ram < 90 ? 9 : 4, $"{ram:0}% em uso no momento da análise. 15 pts abaixo de 80%, 9 abaixo de 90%, 4 acima.")
            : NotEvaluated("Uso de memória RAM", 15));

        f.Add(i.CpuPercent is double cpu
            ? Factor("Uso de processador", 10, cpu < 75 ? 10 : cpu < 90 ? 7 : 3, $"Média de {cpu:0}% durante a amostragem. 10 pts abaixo de 75%, 7 abaixo de 90%, 3 acima.")
            : NotEvaluated("Uso de processador", 10));

        if (i.DefenderRealtime is null && i.ThirdPartyAvActive is null)
            f.Add(NotEvaluated("Proteção antivírus", 8));
        else
        {
            var av = i.DefenderRealtime == true || i.ThirdPartyAvActive == true;
            f.Add(Factor("Proteção antivírus", 8, av ? 8 : 0, av ? "Proteção em tempo real ativa." : "Nenhuma proteção em tempo real ativa foi detectada."));
        }

        f.Add(i.FirewallAllOn is bool fw
            ? Factor("Firewall", 7, fw ? 7 : 2, fw ? "Firewall ativo em todos os perfis." : "Firewall desativado em ao menos um perfil.")
            : NotEvaluated("Firewall", 7));

        f.Add(i.UacEnabled is bool uac
            ? Factor("Controle de Conta de Usuário", 5, uac ? 5 : 0, uac ? "UAC ativado." : "UAC desativado.")
            : NotEvaluated("Controle de Conta de Usuário", 5));

        f.Add(i.CriticalEventsLast7Days is int ev
            ? Factor("Estabilidade (eventos críticos em 7 dias)", 10, ev == 0 ? 10 : ev <= 2 ? 6 : 2, $"{ev} evento(s) crítico(s) no log do sistema. 10 pts com nenhum, 6 com até 2, 2 acima.")
            : NotEvaluated("Estabilidade (eventos críticos em 7 dias)", 10));

        f.Add(i.DevicesWithErrors is int dev
            ? Factor("Dispositivos", 5, dev == 0 ? 5 : 2, dev == 0 ? "Nenhum dispositivo com erro." : $"{dev} dispositivo(s) com erro no Gerenciador de Dispositivos.")
            : NotEvaluated("Dispositivos", 5));

        if (i.MaxTemperatureC is double t)
            f.Add(Factor("Temperaturas", 5, t < 85 ? 5 : t < 95 ? 2 : 0, $"Maior temperatura lida: {t:0} °C (sensores disponíveis)."));
        else
            f.Add(NotEvaluated("Temperaturas", 5));

        var evaluated = f.Where(x => x.Evaluated).ToList();
        var max = evaluated.Sum(x => x.MaxPoints);
        var pts = evaluated.Sum(x => x.Points);
        var score = max > 0 ? (int)Math.Round(pts * 100.0 / max) : 0;
        return new HealthScore { Score = score, Class = HealthScore.Classify(score), Factors = f };
    }

    private static HealthFactor Factor(string n, double max, double pts, string exp) => new() { Name = n, MaxPoints = max, Points = pts, Explanation = exp };
    private static HealthFactor NotEvaluated(string n, double max) => new() { Name = n, MaxPoints = max, Evaluated = false, Explanation = "Não foi possível verificar este fator; ele não altera a pontuação." };
}
