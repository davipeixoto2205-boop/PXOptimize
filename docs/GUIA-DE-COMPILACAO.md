# Guia de compilação e ambiente de desenvolvimento

## Ferramentas

- Windows 10 (19041+) ou 11
- .NET SDK 10 ou superior. O projeto usa `net10.0-windows` (testado com SDK 11.0.100 e runtime 10.0.13).
- Opcional:
  - Visual Studio 2022 17.12+ ou Rider: abra `PXOptimize.sln`.
  - Inno Setup 6, para gerar o instalador.
  - Windows SDK (signtool), para assinar.

## Comandos

```powershell
dotnet restore PXOptimize.sln
```

```powershell
dotnet build PXOptimize.sln -c Debug
```

```powershell
dotnet test PXOptimize.sln
```

```powershell
dotnet run --project src\PXOptimize.App
```

```powershell
.\scripts\publish.ps1 -Runtime win-x64
```

Opções do `publish.ps1`:

- `-Runtime win-arm64`: publicação para ARM64.
- `-FrameworkDependent`: pacote menor, mas exige o .NET Desktop Runtime 10 instalado.
- `-SkipTests`: pula a execução dos testes.

## Argumentos de linha de comando do aplicativo

| Argumento | Efeito |
|---|---|
| `--minimized` | inicia na bandeja (usado por "Iniciar com o Windows") |
| `--scheduled-scan` | análise rápida sem interface e encerra (Agendador de Tarefas) |
| `--scheduled-clean` | limpeza das categorias autorizadas e encerra |
| `--scheduled-report` | relatório HTML em Documentos\PX Optimize e encerra |

## Testes

| Projeto | Conteúdo |
|---|---|
| UnitTests (55) | pontuação, StartupApproved, classificação de serviços, VDF/Steam, requisitos, formatação, anonimização, gargalos |
| SecurityTests (47) | lista de operações permitidas, injeção em parâmetros, serviços protegidos, *path traversal*, pastas pessoais e sensíveis, processos críticos, catálogo da IA, DPAPI |
| IntegrationTests (18) | migrações SQLite, persistência, retenção, exclusão de dados, duplicados, exclusões de limpeza, coleta real de hardware, PDH, processos, eventos, os 5 formatos de relatório |
| PerformanceTests (3) | tempo de amostra, tempo do instantâneo de processos, CPU do coletor (rodam sem paralelismo) |

Os testes não executam operações administrativas nem alteram o sistema. Operações de risco devem ser testadas manualmente em **máquina virtual** antes de cada versão.

## Convenções

- Dados coletados nunca são inventados: use `NA.Text` ("Não disponível").
- Toda escrita no sistema precisa de:
  1. confirmação (`Dialogs.Confirm`) com `RiskLevel`;
  2. `HistoryEntry`;
  3. `RecoveryRecord` com o valor original, ou marcada como irreversível.
- Nova operação administrativa:
  1. adicione-a a `PrivilegedCommand.AllowedOperations`;
  2. escreva a validação em `Validate()`;
  3. implemente-a no `PrivilegedWorker`;
  4. crie um teste em `SecurityTests`.
- Nova migração de banco: acrescente uma string ao final de `PxDatabase.Migrations`. Nunca edite uma migração publicada.
- **Codificação:** os arquivos estão em UTF-8. No Windows PowerShell 5.1, `Get-Content`/`Set-Content` sem `-Encoding UTF8` corrompem os acentos. Prefira o editor ou `[IO.File]::ReadAllText(path, [Text.Encoding]::UTF8)`.
