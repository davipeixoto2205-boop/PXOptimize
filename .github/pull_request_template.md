## O que mudou

## Como foi testado

- [ ] `dotnet build` sem avisos
- [ ] `dotnet test` passando
- [ ] Testado no app (descreva a página/ação)
- [ ] Operações de risco testadas em máquina virtual (se aplicável)

## Nível de risco das alterações no sistema

- [ ] Nenhuma alteração no sistema (somente leitura/interface)
- [ ] Reversível, com `RecoveryRecord`
- [ ] Irreversível, com confirmação de nível 4

## Checklist do projeto

- [ ] Nenhum dado inventado (`NA.Text` quando indisponível)
- [ ] Nenhuma proteção de segurança é desativada
- [ ] Processos externos usam `ArgumentList`
