# Dependências e licenciamento

## Bibliotecas de terceiros (NuGet)

| Pacote | Versão | Uso | Licença |
|---|---|---|---|
| Microsoft.Data.Sqlite | 10.0.16 | Banco de dados local | MIT |
| SQLitePCLRaw.bundle_e_sqlite3 (transitiva) | 2.1.14 | SQLite nativo (2.1.11 tinha vulnerabilidade GHSA-2m69-gcr7-jv3q; a atualização a corrigiu) | Apache-2.0 (SQLite: domínio público) |
| System.Management | 10.0.0 | WMI/CIM | MIT |
| System.Diagnostics.EventLog | 10.0.0 | Leitura do Visualizador de Eventos | MIT |
| System.ServiceProcess.ServiceController | 10.0.0 | Dependências de serviços | MIT |
| System.Security.Cryptography.ProtectedData | 10.0.0 | DPAPI para chaves de API | MIT |
| CommunityToolkit.Mvvm | 8.4.0 | MVVM (ObservableProperty/RelayCommand) | MIT |
| Microsoft.Extensions.DependencyInjection | 10.0.0 | Injeção de dependências | MIT |
| xunit / xunit.runner.visualstudio / Microsoft.NET.Test.Sdk | 2.9.3 / 3.1.4 / 17.14.1 | Testes (não distribuídos) | Apache-2.0 / MIT |

Não há outras dependências: gráficos, indicadores, gerador de PDF e ícone foram feitos no próprio projeto.

## Ferramentas e serviços externos usados em tempo de execução

| Item | Origem | Quando |
|---|---|---|
| sfc, dism, chkdsk, defrag, pnputil, powercfg, ipconfig, netsh, schtasks, fsutil, msiexec, dxdiag | Windows (System32) | ações do usuário |
| PowerShell `Get-AuthenticodeSignature` | Windows | verificação de assinaturas |
| MpCmdRun.exe | Microsoft Defender | verificação rápida |
| nvidia-smi.exe | Driver NVIDIA (se instalado) | leitura de sensores da GPU |
| winget.exe | Gerenciador de Pacotes do Windows (se instalado) | atualizações de programas |
| speed.cloudflare.com | Cloudflare (terceiro) | teste de velocidade, somente com autorização |
| api.openai.com, generativelanguage.googleapis.com, endpoint configurado | provedores de IA | somente se configurados pelo usuário |

## Componente avaliado e descartado

**LibreHardwareMonitor** (MPL-2.0): descartado porque depende do driver WinRing0, que tem vulnerabilidade conhecida (CVE-2020-14979) e é bloqueado pelo Microsoft Defender.

## Licença do PX Optimize

O PX Optimize é distribuído sob a **licença MIT** (arquivo [LICENSE](../LICENSE)). Todas as dependências acima têm licenças compatíveis (MIT ou Apache-2.0). Ao redistribuir binários, mantenha os avisos de licença delas.
