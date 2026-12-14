# PX Optimize — Central Inteligente de Otimização e Diagnóstico

Software para Windows 10/11 que analisa, monitora, diagnostica e otimiza o computador usando **dados reais do sistema**: WMI/CIM, contadores PDH, APIs nativas, Visualizador de Eventos e ferramentas oficiais do Windows. Interface em português do Brasil, tema escuro e claro, modo iniciante e especialista.

**Código aberto sob a [licença MIT](LICENSE). Todos os recursos são gratuitos.**

> Versão 0.3.0 (em desenvolvimento). Veja [docs/FUNCIONALIDADES.md](docs/FUNCIONALIDADES.md) para o que está implementado e para as limitações conhecidas. Contribuições são bem-vindas: leia o [CONTRIBUTING.md](CONTRIBUTING.md).

## Princípios

- **Nada inventado.** Quando um dado não pode ser coletado, a tela mostra "Não disponível".
- **Toda alteração tem nível de risco (1 a 4), confirmação, registro do valor original e reversão quando possível** (Central de recuperação).
- **Menor privilégio.** O aplicativo roda como usuário comum. Operações administrativas usam o `PXOptimize.PrivilegedWorker.exe`, que pede elevação pelo UAC e aceita só uma lista fixa de operações com parâmetros validados.
- **Local-first.** Não há telemetria. Nada sai do computador sem uma ação explícita sua (teste de velocidade, provedor de IA externo).
- **Sem promessas sem medição.** Os relatórios mostram antes e depois medidos; nenhum ganho de FPS é estimado.

## Requisitos

| Item | Versão |
|---|---|
| Sistema | Windows 10 (19041+) ou Windows 11, x64 (ARM64 compila via `-Runtime win-arm64`, mas não foi testado) |
| Para executar a versão publicada | nada (publicação autocontida) |
| Para compilar | .NET SDK 10 ou superior (testado com SDK 11.0.100 e runtime 10.0.13) |
| Instalador (opcional) | Inno Setup 6 |

## Início rápido

```powershell
dotnet build PXOptimize.sln
```

```powershell
dotnet run --project src\PXOptimize.App
```

```powershell
dotnet test PXOptimize.sln
```

```powershell
.\scripts\publish.ps1
```

A publicação vai para `artifacts\win-x64` (funciona como versão portátil). Se o Inno Setup estiver instalado, o instalador é gerado em `artifacts\installer`.

## Estrutura

```
PXOptimize/
├─ src/
│  ├─ PXOptimize.App/              Interface WPF (MVVM, injeção de dependências, 25 páginas, bandeja, widget)
│  ├─ PXOptimize.Core/             Contratos, catálogo de ações, comandos privilegiados, validação de caminhos, pontuação
│  ├─ PXOptimize.Domain/           Modelos (hardware, problemas, registros)
│  ├─ PXOptimize.Infrastructure/   SQLite com migrações, DPAPI, log estruturado, elevação
│  ├─ PXOptimize.Hardware/         WMI/CIM, Registro, discos, bateria, dispositivos, drivers, eventos
│  ├─ PXOptimize.Monitoring/       PDH, processos (NtQuerySystemInformation), alertas, histórico de sensores
│  ├─ PXOptimize.Diagnostics/      Motor de análise (16 módulos), reparo, diagnósticos guiados, gargalos e upgrades
│  ├─ PXOptimize.Optimization/     Inicialização, serviços, planos de energia, programas instalados
│  ├─ PXOptimize.Cleaner/          Limpeza, duplicados (SHA-256), arquivos grandes, mapa de ocupação
│  ├─ PXOptimize.Gaming/           Biblioteca de jogos, Game Booster, requisitos
│  ├─ PXOptimize.Network/          Latência, DNS, velocidade, conexões por processo
│  ├─ PXOptimize.Security/         Defender, firewall, UAC, Secure Boot, TPM, BitLocker, assinaturas
│  ├─ PXOptimize.Recovery/         Restauração de alterações e pontos de restauração
│  ├─ PXOptimize.Benchmarks/       Benchmarks PX-v1 (CPU, RAM, disco)
│  ├─ PXOptimize.AI/               PX AI: motor local + OpenAI / Gemini / Ollama / compatível
│  ├─ PXOptimize.Reporting/        Relatórios PDF, HTML, CSV, JSON e TXT
│  └─ PXOptimize.PrivilegedWorker/ Processo elevado com lista de operações permitidas
├─ tools/  PXOptimize.ReleaseTool (mantenedor: chave de assinatura e manifestos de atualização)
├─ .github/ CI (build + testes + publicação portátil), modelos de issue e PR
├─ tests/  UnitTests · IntegrationTests · SecurityTests · PerformanceTests
├─ assets/ Icons · Images · (Fonts, Themes, Localization reservados)
├─ installer/ PXOptimize.iss
├─ docs/
└─ scripts/ publish.ps1
```

## Documentação

- [Arquitetura e documentação técnica](docs/ARQUITETURA.md)
- [Manual do usuário](docs/MANUAL-DO-USUARIO.md)
- [Guia de compilação e ambiente de desenvolvimento](docs/GUIA-DE-COMPILACAO.md)
- [Guia de instalação](docs/GUIA-DE-INSTALACAO.md)
- [Dependências e licenciamento](docs/DEPENDENCIAS-E-LICENCAS.md)
- [Atualizações assinadas](docs/ATUALIZACOES.md)
- [Funcionalidades implementadas e limitações conhecidas](docs/FUNCIONALIDADES.md)
- [Changelog](CHANGELOG.md)

## Comunidade

- [Como contribuir](CONTRIBUTING.md)
- [Código de conduta](CODE_OF_CONDUCT.md)
- [Política de segurança](SECURITY.md) — relate vulnerabilidades de forma privada

## Aviso

O PX Optimize altera configurações do Windows somente com a sua confirmação, e cada alteração registra como ser desfeita. Mesmo assim, o software é fornecido "no estado em que se encontra", sem garantias (veja a [licença](LICENSE)). Mantenha backups e crie pontos de restauração.
