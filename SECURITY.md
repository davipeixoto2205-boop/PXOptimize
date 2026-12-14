# Política de segurança

O PX Optimize executa operações administrativas (serviços, SFC/DISM, rede, drivers) por meio de um processo elevado. Falhas de segurança são levadas a sério.

## Como relatar uma vulnerabilidade

**Não abra uma *issue* pública.** Use o relatório privado do GitHub: aba **Security > Report a vulnerability** do repositório.

Inclua:

- versão do PX Optimize e do Windows;
- passos para reproduzir;
- impacto (ex.: escalada de privilégio, execução de comando, exclusão de arquivos fora das regras, vazamento de dados).

Respondemos assim que possível e publicamos a correção com os devidos créditos, se você quiser.

## Escopo de interesse

- Contornar a lista de operações permitidas ou a validação do `PXOptimize.PrivilegedWorker`.
- Injeção de comandos em processos externos.
- Exclusão de arquivos fora das raízes permitidas ou em pastas pessoais ou sensíveis.
- Aceitação de atualização sem assinatura válida ou com hash diferente.
- Vazamento de chaves de API ou de dados de clientes (cifrados com DPAPI).
- O PX AI executar algo fora do catálogo de ações ou sem confirmação.

## Versões suportadas

Somente a versão mais recente recebe correções.
