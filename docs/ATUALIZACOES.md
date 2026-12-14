# Atualizações assinadas

O PX Optimize verifica atualizações por um **manifesto JSON assinado** pelo mantenedor. É assim que versões oficiais são distinguidas de cópias modificadas.

## Como o aplicativo valida

1. A URL do manifesto (Configurações > Atualizações) precisa ser **HTTPS**.
2. A assinatura ECDSA P-256 do manifesto precisa conferir com `UpdateVerifier.PublisherPublicKey`. Ela cobre versão, URL do instalador e SHA-256.
3. A versão do manifesto precisa ser maior que a instalada.
4. O instalador é baixado e o **SHA-256** é comparado com o valor assinado; se não bater, o arquivo é descartado.
5. O instalador só roda com **confirmação do usuário**. Não há atualização silenciosa.

## Publicar uma versão (mantenedor)

Gere uma única vez o par de chaves, **fora do repositório**:

```powershell
dotnet run --project tools\PXOptimize.ReleaseTool -- keygen C:\caminho\seguro\fora-do-repo
```

Copie o conteúdo de `publisher-public.txt` para `UpdateVerifier.PublisherPublicKey`. **Guarde a chave privada com backup e nunca a envie ao repositório.** O `.gitignore` ignora arquivos `*.pem`.

Para cada versão:

```powershell
.\scripts\publish.ps1
```

```powershell
dotnet run --project tools\PXOptimize.ReleaseTool -- manifest --key C:\caminho\seguro\publisher-private.pem --version 0.3.0 --url https://github.com/<usuario>/<repo>/releases/download/v0.3.0/PXOptimize-Setup-0.3.0-win-x64.exe --file artifacts\installer\PXOptimize-Setup-0.3.0-win-x64.exe --notes "Novidades"
```

Anexe o instalador e o `update.json` a um Release do GitHub. A URL do manifesto pode ser `https://github.com/<usuario>/<repo>/releases/latest/download/update.json`.

## Forks

Um fork deve gerar a própria chave e trocar `UpdateVerifier.PublisherPublicKey`. Assim, as atualizações oficiais e as do fork não se confundem.
