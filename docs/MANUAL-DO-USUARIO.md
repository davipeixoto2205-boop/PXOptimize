# Manual do usuário — PX Optimize

## Primeiros passos

1. Abra o PX Optimize. A **Visão geral** mostra o resumo do computador e os indicadores ao vivo.
2. Clique em **Analisar meu PC**. A análise rápida leva cerca de 30 segundos e calcula a **pontuação de saúde**:

   | Faixa | Classificação |
   |---|---|
   | 90–100 | Excelente |
   | 75–89 | Bom |
   | 50–74 | Atenção |
   | 25–49 | Ruim |
   | 0–24 | Crítico |

3. Em **Análise inteligente**, clique em um item para ver evidências, causa, impacto e solução. Itens marcados como **Suspeita** são indícios, não diagnósticos confirmados.
4. Use **Corrigir / abrir solução** quando disponível. Toda alteração mostra antes o nível de risco e se pode ser desfeita.

## Modo iniciante e especialista

O botão **Modo** no topo alterna entre os dois. O modo especialista mostra também **Serviços**, **Drivers** e **Ferramentas avançadas**.

## Otimização Inteligente

1. Escolha um perfil:
   - **Equilibrado**
   - **Desempenho**
   - **Economia**
   - **PC fraco**
   - **Produtividade**
   - **Personalizado**
2. Clique em **Analisar oportunidades**. Cada ação mostra o estado anterior, o novo estado, o benefício e os riscos. Marque o que deseja.
3. Clique em **Aplicar selecionadas**. Por padrão, um ponto de restauração é criado antes (o Windows pedirá permissão).
4. No fim, o **relatório comparativo** mostra os valores medidos antes e depois.

## Limpeza

- **Limpeza inteligente:** escolha as categorias, confira a prévia (desmarque o que quiser manter) e clique em **Limpar selecionados**. Arquivos em uso são mantidos.
  - Temporários excluídos **não** vão para a Lixeira.
  - Esvaziar a Lixeira é irreversível e pede uma confirmação própria.
- **Arquivos grandes, duplicados e antigos:** nada é marcado automaticamente (nos duplicados, a cópia mais antiga fica desmarcada). Os itens removidos vão **para a Lixeira**, de onde podem ser recuperados.
- **Exclusões:** caminhos ou extensões que nunca serão limpos.

Documentos, fotos, vídeos, projetos, saves de jogos, senhas, cookies e perfis de navegador nunca entram nas categorias automáticas.

## Modo Gamer

1. Clique em **Detectar jogos**, ou em **Adicionar manualmente** para escolher o executável.
2. Escolha o plano de energia e, se quiser, a prioridade elevada. Clique em **Iniciar com Booster**.
3. Ao fechar o jogo, tudo volta ao estado anterior automaticamente.

O **Verificador de requisitos** compara o seu PC com os requisitos copiados da página oficial do jogo.

## Inicialização e serviços

- Desativar um item da inicialização não apaga nada: pode ser reativado ou restaurado na **Central de recuperação**.
- Serviços essenciais, de segurança, de atualização e de recuperação são protegidos e não podem ser desativados.

## Internet e rede

- Os testes de latência, estabilidade e DNS são locais.
- O **teste de velocidade** usa o serviço público speed.cloudflare.com e só roda com a sua autorização.
- **Renovar IP** e **Restaurar rede** interrompem a conexão; a restauração exige reiniciar o computador.

## Assistente IA (PX AI)

- Sem configuração, responde com o **motor local**, baseado nos dados medidos.
- Para conversas livres, configure em **Configurações** um destes provedores: OpenAI, Gemini, Ollama (local) ou um provedor compatível. A chave é cifrada.
- O PX AI nunca executa nada sozinho: sugestões aparecem como botões que pedem confirmação.

## Central de recuperação

Lista as alterações com valor original e permite restaurar uma a uma ou todas em lote. Operações irreversíveis aparecem como tal. Também cria pontos de restauração e abre a Restauração do Sistema do Windows.

## Relatórios

Escolha o formato (PDF, HTML, TXT, CSV ou JSON), marque **Anonimizar** para remover nome de usuário, nome do computador, MAC e caminhos pessoais, e clique em **Gerar relatório**.

## Bandeja, widget e alertas

- Ao fechar a janela, o PX Optimize continua na bandeja, se essa opção estiver ativa. Para sair, use o menu do ícone > **Sair**.
- O botão de janela no topo abre o **widget flutuante**.
- Os alertas exigem condição sustentada (CPU ou RAM por 1 minuto, temperatura por 30 segundos) e não se repetem dentro do intervalo configurado.

## Privacidade

Tudo fica no seu computador em `%LOCALAPPDATA%\PXOptimize`. Em **Configurações > Privacidade e dados** você pode exportar ou apagar todos os dados.
