# Arquitetura do PX Optimize

## Decisão de plataforma de interface: WPF em vez de WinUI 3

A especificação pede WinUI 3 "preferencialmente". O ambiente de desenvolvimento tinha apenas o .NET SDK 11 com runtime 10, sem templates nem pacotes do Windows App SDK. Compilar WinUI 3 pela linha de comando é instável (o compilador XAML depende do Visual Studio), e um aplicativo WinUI 3 não empacotado exige distribuir o runtime do Windows App SDK.

Por isso a interface foi feita em **WPF (.NET 10)**, que:

- compila e testa de forma reproduzível com `dotnet build`;
- roda em Windows 10 e 11 sem dependências extras;
- permite publicação autocontida em uma pasta (versão portátil) e via Inno Setup.

Toda a lógica fica em bibliotecas sem dependência de interface. Os ViewModels usam CommunityToolkit.Mvvm, que também é compatível com WinUI 3. Migrar para WinUI 3 significa reescrever somente `PXOptimize.App` (XAML e serviços de janela).

## Camadas

```
App (WPF, MVVM) ──► Diagnostics, AI, Gaming, Recovery, Reporting, Benchmarks
                     │
                     ├─► Optimization, Cleaner, Network, Security, Monitoring
                     │        │
                     │        └─► Hardware (WMI/CIM, Registro, eventos)
                     ▼
                   Core (contratos, regras de segurança, pontuação) ──► Domain (modelos)
Infrastructure (SQLite, DPAPI, log, elevação) implementa os contratos do Core.
PrivilegedWorker (processo separado, elevado) ──► Core (mesma validação), Hardware, Cleaner
```

- **Leitura e escrita separadas.** Os coletores (`HardwareCollector`, `MetricsSampler`, `ProcessMonitor`, `EventReader`, `SecurityCenter`) só leem. Toda escrita passa por gerenciadores (`StartupManager`, `ServiceManager`, `PowerPlanManager`, `ProgramsManager`, `CleanupEngine`, `RecoveryService`), que registram histórico e dados de recuperação.
- **Injeção de dependências:** `Microsoft.Extensions.DependencyInjection` em `App.xaml.cs` (`BuildServices`). Todos os serviços são singletons; as páginas são descobertas por reflexão (`PageViewModel`).
- **Assíncrono e cancelável:** operações longas usam `Task.Run` e `CancellationToken`. Toda página tem o botão Cancelar (`PageViewModel.Cancel`).
- **Tratamento centralizado de erros:** `PageViewModel.Guard`, `App.OnUiException`, `UnhandledException` e `UnobservedTaskException` registram no log estruturado (JSON por linha em `%LOCALAPPDATA%\PXOptimize\logs`).
- **Cache de dados estáticos:** o snapshot de hardware é coletado uma vez; volumes e bateria são atualizados sob demanda.
- **Isolamento de falhas:** cada módulo de análise roda em `try/catch` próprio. A falha de um aparece em `ScanResult.ModuleErrors` e não interrompe os demais.

## Segurança das operações (seção 32 da especificação)

| Nível | Exemplos | Confirmação |
|---|---|---|
| 1 — Leitura | análises, DISM /CheckHealth, chkdsk /scan | não (ou informativa) |
| 2 — Reversível | inicialização, plano de energia, limpeza de temporários, envio à Lixeira | diálogo com risco e reversibilidade |
| 3 — Avançada | serviços, encerrar processo, SFC, DISM RestoreHealth | diálogo com destaque |
| 4 — Crítica/irreversível | esvaziar Lixeira, desinstalar, restaurar rede | caixa obrigatória "Entendo os riscos" |

**Processo privilegiado:** `ElevationService` inicia `PXOptimize.PrivilegedWorker.exe` com `runas` e passa um `PrivilegedCommand` serializado em Base64. Proteções aplicadas:

- `PrivilegedCommand.Validate()` roda no aplicativo **e** no worker, em defesa em profundidade;
- só são aceitas operações de `AllowedOperations`;
- nomes de serviço, letras de unidade e textos passam por expressões regulares restritivas;
- serviços protegidos (Defender, firewall, Windows Update, VSS, essenciais) nunca podem ser desativados ou parados;
- processos externos são iniciados com `ArgumentList`, sem shell e sem concatenação de strings;
- o resultado volta por arquivo `{guid}.json` em `%LOCALAPPDATA%\PXOptimize\worker` (o caminho é validado; nenhuma porta é aberta);
- o worker grava uma auditoria em `%ProgramData%\PXOptimize\audit`.

**Proteção de arquivos (`PathGuard`):**

- a limpeza automática só remove arquivos sob a raiz da categoria, fora de pastas pessoais (Documentos, Imagens, Vídeos, Músicas, Área de Trabalho) e fora de caminhos sensíveis (saves de jogos, `.ssh`, perfis de navegador, cookies, cofres de senha, repositórios);
- pontos de reparse não são seguidos;
- cada caminho é revalidado imediatamente antes da exclusão.

**Processos críticos (`ProcessGuard`):** a lista de processos do Windows, PIDs ≤ 4 e o próprio aplicativo não podem ser encerrados. Também é verificado se o PID foi reutilizado (comparando a hora de início).

**Segredos:** chaves de API são cifradas com DPAPI (`CurrentUser` + entropia), nunca aparecem em texto simples e ficam fora da exportação de dados.

**IA:** o PX AI só pode citar IDs de `ActionCatalog` no formato `[[acao:id]]`. IDs desconhecidos são descartados. A ação aparece como botão e passa pelo mesmo diálogo de confirmação. O contexto enviado a provedores externos é um resumo técnico anonimizado (sem nome de usuário, nome do computador, MAC ou caminhos pessoais) e só é enviado se a opção estiver ativa.

## Coleta de dados

| Dado | Fonte |
|---|---|
| CPU, placa-mãe, BIOS, memória, GPU | WMI `root\cimv2` (Win32_*) e Registro (VRAM de 64 bits, `~MHz`) |
| Instruções da CPU | `System.Runtime.Intrinsics` (detecção real em tempo de execução) |
| Discos e saúde | `root\Microsoft\Windows\Storage` (MSFT_PhysicalDisk; MSFT_StorageReliabilityCounter via worker) |
| Uso de CPU, núcleos, frequência efetiva, disco, GPU, VRAM, zonas térmicas | PDH com nomes em inglês (`PdhAddEnglishCounter`), independentes do idioma |
| Memória e memória comprometida | `GlobalMemoryStatusEx`, `GetPerformanceInfo` |
| Processos | `NtQuerySystemInformation(SystemProcessInformation)`: uma chamada para todos os processos |
| GPU NVIDIA (temperatura, clocks, consumo, ventoinha) | `nvidia-smi` oficial, quando instalado (a cada 10 s) |
| Eventos | `EventLogReader` com XPath |
| Segurança | `MSFT_MpComputerStatus`, `SecurityCenter2`, `MSFT_NetFirewallProfile`, Registro, propriedade de shell do BitLocker |
| Conexões por processo | `GetExtendedTcpTable` / `GetExtendedUdpTable` |

**LibreHardwareMonitor não é usado.** Ele depende do driver WinRing0, que tem vulnerabilidade conhecida (CVE-2020-14979) e é bloqueado pelo Microsoft Defender. Isso contrariaria os princípios de segurança do projeto. Por consequência, temperatura e consumo da CPU, além das ventoinhas, ficam "Não disponíveis" na maioria das placas (ver limitações).

## Banco de dados

SQLite em `%LOCALAPPDATA%\PXOptimize\data\pxoptimize.db`, modo WAL. As migrações versionadas ficam em `PxDatabase.Migrations`; a tabela `SchemaVersion` guarda as aplicadas. Tabelas: SystemSnapshots, HardwareComponents, SensorReadings, ScanResults, DetectedIssues, OptimizationActions, OptimizationHistory, RecoveryRecords, InstalledApplications, GameProfiles, BenchmarkResults, Alerts, ScheduledTasks, UserSettings, AIConversations e GeneratedReports.

**Retenção** (aplicada na inicialização):

- leituras de sensores, alertas, conversas, snapshots e listas de programas seguem o número de dias configurado (padrão 30);
- análises e histórico de alterações são mantidos por no mínimo 365 dias, para auditoria;
- registros de recuperação nunca são apagados automaticamente.

## Pontuação de saúde

`HealthScoreCalculator` soma fatores com pontuação máxima e explicação: espaço livre (20), saúde dos discos (20), RAM (15), CPU (10), antivírus (8), firewall (7), UAC (5), eventos críticos em 7 dias (10), dispositivos com erro (5) e temperaturas (5). **Fatores que não puderam ser verificados saem da conta** (não reduzem a nota). O resultado é normalizado para 0–100. Todos os critérios aparecem na interface e nos relatórios.

## Desempenho (medido nesta máquina: Ryzen 5 5600X, Windows 11)

| Métrica | Meta | Medido |
|---|---|---|
| Uma amostra de métricas | < 150 ms | 6–13 ms |
| Instantâneo de todos os processos (~310) | < 250 ms | ~3 ms |
| CPU do coletor a 1 Hz | < 4 % de um núcleo | 2,2–3,4 % de um núcleo (≈0,2–0,3 % da CPU total) |
| Janela minimizada | — | coleta a cada 4 s ou mais e sem atualizações de tela |

Esses números vêm de `tests/PerformanceTests` e precisam ser validados em máquinas mais fracas antes da distribuição comercial.
