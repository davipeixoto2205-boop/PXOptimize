namespace PXOptimize.Domain;

/// <summary>Gravidade de um problema detectado.</summary>
public enum Severity { Informativo = 0, Baixa = 1, Media = 2, Alta = 3, Critica = 4 }

/// <summary>Níveis de segurança das operações (seção 32 da especificação).</summary>
public enum RiskLevel
{
    /// <summary>Nível 1: leitura e diagnóstico.</summary>
    Leitura = 1,
    /// <summary>Nível 2: alteração simples e reversível.</summary>
    Reversivel = 2,
    /// <summary>Nível 3: alteração avançada com impacto potencial.</summary>
    Avancada = 3,
    /// <summary>Nível 4: operação crítica ou irreversível.</summary>
    Critica = 4
}

public enum HealthClass { Critico, Ruim, Atencao, Bom, Excelente }

public enum ScanMode { Rapida, Completa, Personalizada }

public enum UserMode { Iniciante, Especialista }

public enum AppTheme { Escuro, Claro }


public enum DiskMediaKind { Desconhecido, HDD, SSD, SCM }

public static class EnumText
{
    public static string Text(this Severity s) => s switch
    {
        Severity.Informativo => "Informativo",
        Severity.Baixa => "Baixa",
        Severity.Media => "Média",
        Severity.Alta => "Alta",
        Severity.Critica => "Crítica",
        _ => s.ToString()
    };

    public static string Text(this RiskLevel r) => r switch
    {
        RiskLevel.Leitura => "Nível 1 — Leitura e diagnóstico",
        RiskLevel.Reversivel => "Nível 2 — Alteração simples e reversível",
        RiskLevel.Avancada => "Nível 3 — Alteração avançada com impacto potencial",
        RiskLevel.Critica => "Nível 4 — Operação crítica ou irreversível",
        _ => r.ToString()
    };

    public static string Text(this HealthClass c) => c switch
    {
        HealthClass.Excelente => "Excelente",
        HealthClass.Bom => "Bom",
        HealthClass.Atencao => "Atenção",
        HealthClass.Ruim => "Ruim",
        HealthClass.Critico => "Crítico",
        _ => c.ToString()
    };

    public static string Text(this ScanMode m) => m switch
    {
        ScanMode.Rapida => "Análise rápida",
        ScanMode.Completa => "Análise completa",
        ScanMode.Personalizada => "Análise personalizada",
        _ => m.ToString()
    };
}
