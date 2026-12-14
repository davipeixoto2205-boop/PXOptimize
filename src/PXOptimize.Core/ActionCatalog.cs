using PXOptimize.Domain;

namespace PXOptimize.Core;

/// <summary>
/// Catálogo de ações autorizadas. A IA pode apenas sugerir IDs deste catálogo;
/// a execução sempre passa pela interface com confirmação do usuário.
/// </summary>
public static class ActionCatalog
{
    public static readonly IReadOnlyList<CatalogAction> All = new List<CatalogAction>
    {
        new("clean.temp", "Limpar arquivos temporários", "Remove arquivos temporários do usuário, relatórios de erro e caches de shaders.", RiskLevel.Reversivel, false, false,
            "Libera espaço em disco.", "Arquivos temporários removidos não vão para a Lixeira. Arquivos em uso são ignorados."),
        new("clean.open", "Abrir Limpeza inteligente", "Abre a página de limpeza para revisar categorias.", RiskLevel.Leitura, true, false, "Revisão manual.", "Nenhum."),
        new("startup.open", "Revisar inicialização", "Abre o gerenciador de inicialização.", RiskLevel.Leitura, true, false, "Pode reduzir o tempo de inicialização.", "Nenhum ao revisar."),
        new("power.balanced", "Ativar plano Equilibrado", "Ativa o plano de energia Equilibrado do Windows.", RiskLevel.Reversivel, true, false, "Equilíbrio entre desempenho e consumo.", "Nenhum relevante."),
        new("power.high", "Ativar plano Alto desempenho", "Ativa o plano Alto desempenho, se existir no sistema.", RiskLevel.Reversivel, true, false, "Mantém clocks mais altos.", "Maior consumo de energia e temperatura."),
        new("dns.flush", "Limpar cache DNS", "Executa ipconfig /flushdns.", RiskLevel.Reversivel, true, false, "Resolve problemas de resolução de nomes desatualizada.", "Nenhum; o cache é reconstruído automaticamente."),
        new("defender.quickscan", "Verificação rápida do Microsoft Defender", "Inicia uma verificação rápida pelo Microsoft Defender.", RiskLevel.Leitura, true, false, "Verifica ameaças comuns.", "Uso temporário de CPU e disco."),
        new("defender.open", "Abrir Segurança do Windows", "Abre o aplicativo Segurança do Windows.", RiskLevel.Leitura, true, false, "Revisar proteção.", "Nenhum."),
        new("update.open", "Abrir Windows Update", "Abre as configurações do Windows Update.", RiskLevel.Leitura, true, false, "Instalar atualizações pendentes.", "Nenhum."),
        new("repair.sfc", "Verificar arquivos do sistema (SFC)", "Executa sfc /scannow com privilégios de administrador.", RiskLevel.Avancada, false, true, "Repara arquivos de sistema corrompidos.", "Demorado; arquivos podem ser substituídos por versões originais."),
        new("repair.dism", "Reparar imagem do Windows (DISM)", "Executa DISM /RestoreHealth.", RiskLevel.Avancada, false, true, "Repara o repositório de componentes.", "Demorado; pode usar o Windows Update para baixar arquivos."),
        new("storage.open", "Abrir Armazenamento", "Abre o gerenciador de armazenamento para verificar discos.", RiskLevel.Leitura, true, false, "Revisão de saúde dos discos.", "Nenhum."),
        new("drivers.open", "Abrir Central de drivers", "Abre a lista de dispositivos com erro.", RiskLevel.Leitura, true, false, "Identificar drivers com problema.", "Nenhum."),
        new("processes.open", "Abrir Processos", "Abre o gerenciador de processos ordenado por consumo.", RiskLevel.Leitura, true, false, "Identificar programas pesados.", "Nenhum."),
        new("network.open", "Abrir Internet e rede", "Abre a central de diagnóstico de rede.", RiskLevel.Leitura, true, false, "Diagnóstico de conexão.", "Nenhum."),
        new("restorepoint.create", "Criar ponto de restauração", "Cria um ponto de restauração do sistema.", RiskLevel.Reversivel, true, true, "Permite voltar o sistema a um estado anterior.", "Ocupa espaço em disco reservado à Proteção do Sistema."),
        new("recyclebin.empty", "Esvaziar Lixeira", "Exclui permanentemente os itens da Lixeira.", RiskLevel.Critica, false, false, "Libera espaço.", "Irreversível: os itens não poderão ser recuperados."),
    };

    public static CatalogAction? Find(string id) => All.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}
