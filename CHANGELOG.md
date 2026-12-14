# Changelog

## [0.3.0] — 2026-12-14

Projeto aberto sob a licença MIT.

### Alterado

- Todos os recursos são gratuitos: as edições Free/Pro/Technician e o sistema de licenças foram removidos. A página **Clientes e atendimentos** e os relatórios com logotipo ficam disponíveis para todos.
- `tools/PXOptimize.LicenseTool` virou `tools/PXOptimize.ReleaseTool`, que só gera a chave de assinatura e assina manifestos de atualização.
- A verificação de atualizações assinadas foi mantida (`UpdateVerifier.PublisherPublicKey`).

### Adicionado

- LICENSE (MIT), CONTRIBUTING, SECURITY, CODE_OF_CONDUCT, modelos de issue e de pull request.
- CI no GitHub Actions: build com avisos tratados como erro, testes e publicação portátil como artefato.
- docs/ATUALIZACOES.md.

### Removido

- docs/LICENCIAMENTO.md e os testes de licença.

## [0.2.0] — 2026-12-14

Fase 5 — Comercialização.

### Adicionado

- Edições Free/Pro/Technician com licenças assinadas (ECDSA P-256), validadas offline, com vencimento e vínculo ao computador opcionais. Páginas e funções pagas mostram um painel de cadeado com explicação; nenhuma função de recuperação ou segurança é bloqueada.
- `tools/PXOptimize.LicenseTool`: geração de chaves, emissão e verificação de licenças, assinatura de manifestos de atualização.
- Página **Clientes e atendimentos** (Technician): cadastro com nome, contato e observações cifrados com DPAPI; atendimentos com identificador anônimo do computador e pontuações antes/depois; relatório de atendimento.
- Relatórios com logotipo (Technician) e identificador do computador.
- Sistema de atualização: manifesto HTTPS assinado, verificação de SHA-256 e instalação somente com confirmação.
- Migração de banco v2 (tabelas Clients e ServiceVisits).
- 24 testes novos de licenciamento, atualização, proteção de dados de clientes e logotipo (147 no total).

### Alterado

- A edição não é mais uma configuração editável; ela vem somente de licença válida.
- A gravação do histórico de sensores e a manutenção agendada respeitam a edição.

## [0.1.0] — 2026-12-14

Primeira versão funcional (fases 1 a 4 da especificação, com a fase 5 parcial).

### Adicionado

- Solução com 17 projetos (App + 16 bibliotecas/serviços) e 4 projetos de teste (123 testes).
- Interface WPF com 25 páginas, tema escuro e claro, modo iniciante/especialista, menu recolhível, bandeja do sistema, widget flutuante e instância única.
- Coleta real de hardware (WMI/CIM, Registro, PDH, APIs nativas) e monitoramento em tempo real com histórico em SQLite.
- Análise inteligente com 16 módulos, pontuação de saúde transparente e analisador de gargalos e upgrades.
- Otimização Inteligente com seis perfis, ponto de restauração e relatório comparativo medido.
- Limpeza com prévia, exclusões, duplicados por SHA-256, arquivos grandes e antigos, envio à Lixeira e manutenção agendada.
- Gerenciadores de processos, inicialização, serviços, programas, drivers e planos de energia.
- Centrais de rede, segurança, reparo (SFC/DISM/chkdsk), bateria, benchmarks (PX-v1) e Modo Gamer (detecção de 9 plataformas e Booster).
- PX AI com motor local e provedores OpenAI, Gemini, Ollama e compatível, restrito a um catálogo de ações com confirmação.
- Relatórios em PDF, HTML, CSV, JSON e TXT com anonimização.
- Central de recuperação com restauração individual e em lote.
- Processo privilegiado com lista de operações permitidas, validação dupla e auditoria.
- Script de publicação (autocontido, SHA256SUMS, assinatura opcional) e instalador Inno Setup.

### Segurança

- Microsoft.Data.Sqlite atualizado para 10.0.16 (SQLite nativo 2.1.14) para corrigir a vulnerabilidade GHSA-2m69-gcr7-jv3q.
- O driver WinRing0 (LibreHardwareMonitor) não é usado.
