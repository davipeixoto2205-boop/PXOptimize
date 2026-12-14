# Guia de instalação

## Instalador (recomendado)

1. Execute `PXOptimize-Setup-<versão>-win-x64.exe`. O instalador pede administrador para gravar em Arquivos de Programas.
2. Escolha:
   - **Criar atalho na área de trabalho**
   - **Iniciar com o Windows** (opcional; abre minimizado na bandeja)
3. Ao concluir, o PX Optimize abre como usuário comum. Funções administrativas pedem permissão (UAC) apenas quando usadas.

**Desinstalação** (Configurações do Windows > Aplicativos, ou o atalho "Desinstalar PX Optimize"):

- remove o programa, as tarefas agendadas do PX Optimize, a entrada de inicialização e o log de auditoria;
- **pergunta** se você quer apagar também configurações, histórico e relatórios (`%LOCALAPPDATA%\PXOptimize`).

## Versão portátil

Copie a pasta `artifacts\win-x64` gerada por `scripts\publish.ps1` e execute `PXOptimize.exe`.

Limitações da versão portátil:

- os dados ficam em `%LOCALAPPDATA%\PXOptimize` da máquina, não na pasta do programa;
- não há desinstalador nem atalhos automáticos;
- se você ativar "Iniciar com o Windows" ou a manutenção agendada, desative essas opções em Configurações antes de apagar a pasta;
- verifique a integridade comparando os arquivos com `SHA256SUMS.txt`.

## Requisitos

- Windows 10 versão 2004 (build 19041) ou superior, ou Windows 11, em x64.
- A publicação autocontida dispensa instalar o .NET.
- Cerca de 160 MB de disco.

## Distribuição comercial (checklist)

1. Obtenha um certificado de assinatura de código (OV ou EV) e defina `PX_SIGN_CERT_THUMBPRINT` antes de rodar `publish.ps1`.
2. Configure o SignTool no Inno Setup e descomente `SignTool`/`SignedUninstaller` em `installer\PXOptimize.iss`.
3. Atualize `Version` em `Directory.Build.props`, `AppVersion` no `.iss` e o `CHANGELOG.md`.
4. Teste instalação, uso, desinstalação e operações administrativas em VMs com Windows 10 e 11.
