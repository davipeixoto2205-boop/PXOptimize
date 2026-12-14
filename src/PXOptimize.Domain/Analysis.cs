namespace PXOptimize.Domain;

/// <summary>Problema identificado por uma análise. Suspeitas são marcadas com <see cref="IsConfirmed"/> = false.</summary>
public sealed class DetectedIssue
{
    public string Key { get; set; } = "";
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Evidence { get; set; } = new();
    public string PossibleCause { get; set; } = "";
    public string Impact { get; set; } = "";
    public Severity Severity { get; set; }
    public string Recommendation { get; set; } = "";
    public string Risks { get; set; } = "Nenhum risco ao apenas revisar.";
    public bool Reversible { get; set; } = true;
    /// <summary>Ação do catálogo que corrige ou ajuda a corrigir o problema (pode ser nula).</summary>
    public string? FixActionId { get; set; }
    /// <summary>true = diagnóstico confirmado por evidência direta; false = suspeita/indício.</summary>
    public bool IsConfirmed { get; set; } = true;

    public string SeverityText => Severity.Text();
    public string ConfidenceText => IsConfirmed ? "Confirmado" : "Suspeita (requer verificação)";
    public string EvidenceText => string.Join(Environment.NewLine, Evidence.Select(e => "• " + e));
    public string ReversibleText => Reversible ? "Sim" : "Não";
}

public sealed class HealthFactor
{
    public string Name { get; set; } = "";
    public double Points { get; set; }
    public double MaxPoints { get; set; }
    public bool Evaluated { get; set; } = true;
    public string Explanation { get; set; } = "";
    public string PointsText => Evaluated ? $"{Points:0.#} / {MaxPoints:0.#}" : "Não avaliado";
}

public sealed class HealthScore
{
    public int Score { get; set; }
    public HealthClass Class { get; set; }
    public List<HealthFactor> Factors { get; set; } = new();
    public string ClassText => Class.Text();
    public static HealthClass Classify(int score) => score switch
    {
        >= 90 => HealthClass.Excelente,
        >= 75 => HealthClass.Bom,
        >= 50 => HealthClass.Atencao,
        >= 25 => HealthClass.Ruim,
        _ => HealthClass.Critico
    };
}

public sealed class ScanResult
{
    public long Id { get; set; }
    public ScanMode Mode { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public List<DetectedIssue> Issues { get; set; } = new();
    public HealthScore Health { get; set; } = new();
    public List<string> ModulesRun { get; set; } = new();
    public List<string> ModuleErrors { get; set; } = new();
}

/// <summary>Entrada do catálogo de ações autorizadas. A IA e a interface só podem solicitar ações deste catálogo.</summary>
public sealed record CatalogAction(string Id, string Name, string Description, RiskLevel Risk, bool Reversible, bool RequiresAdmin, string Benefit, string Risks);
