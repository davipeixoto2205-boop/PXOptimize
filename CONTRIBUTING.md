# Como contribuir

Obrigado pelo interesse no PX Optimize! Contribuições são bem-vindas: correções, novos diagnósticos, traduções, testes e documentação.

## Antes de começar

- Para mudanças grandes, abra primeiro uma *issue* descrevendo a proposta.
- Leia [docs/ARQUITETURA.md](docs/ARQUITETURA.md) e [docs/GUIA-DE-COMPILACAO.md](docs/GUIA-DE-COMPILACAO.md).

## Regras do projeto (obrigatórias)

1. **Nada de dados inventados.** Se uma informação não puder ser coletada, mostre `NA.Text` ("Não disponível").
2. **Toda alteração no sistema** precisa de:
   - confirmação com `RiskLevel`;
   - registro no histórico (`HistoryEntry`);
   - valor original guardado (`RecoveryRecord`), ou a operação marcada como irreversível.
3. **Operações administrativas** só passam pelo `PXOptimize.PrivilegedWorker`. A operação precisa estar em `PrivilegedCommand.AllowedOperations`, com validação em `Validate()` e teste em `tests/SecurityTests`.
4. **Nunca** desative antivírus, firewall, Windows Update ou recursos de recuperação para ganhar desempenho. Também não "limpe o Registro" nem "libere RAM" artificialmente.
5. **Sem promessas sem medição:** não afirme ganhos de FPS ou de desempenho sem medir antes e depois.
6. **Processos externos** são chamados com `ArgumentList` (sem shell e sem concatenar strings).
7. **Sem drivers de kernel vulneráveis** (ex.: WinRing0).

## Fluxo

```powershell
dotnet build PXOptimize.sln
```

```powershell
dotnet test PXOptimize.sln
```

- O build precisa terminar sem avisos e os testes precisam passar. A CI do GitHub roda o mesmo.
- Textos da interface em português do Brasil.
- Os arquivos usam UTF-8. No Windows PowerShell 5.1, evite `Get-Content`/`Set-Content` sem `-Encoding UTF8`: eles corrompem acentos.
- Teste operações de risco (serviços, SFC/DISM, rede) em **máquina virtual**.
- Descreva no *pull request* o que mudou, como você testou e qual o nível de risco.

## Licença

Ao contribuir, você concorda que sua contribuição será distribuída sob a [licença MIT](LICENSE).
