# Funcionalidades implementadas e limitações conhecidas

Legenda: ✅ implementado e verificado · 🟡 parcial (o que falta está descrito) · ⛔ não implementado (motivo e alternativa indicados)

As capturas de verificação foram feitas em um PC real (Ryzen 5 5600X, RTX 3060 Ti, Windows 11 26H2). A análise rápida encontrou 6 itens reais e deu pontuação 90.

## Páginas (25)

| # | Página | Estado | Observações |
|---|---|---|---|
| 1 | Visão geral | ✅ | Pontuação com fatores, CPU/RAM/GPU/rede ao vivo, hardware, bateria, inicialização, espaço recuperável, alertas e os seis botões de ação |
| 2 | Análise inteligente | ✅ | Rápida, completa e personalizada; 16 módulos; cada item traz evidências, causa, impacto, gravidade, solução, riscos, reversibilidade, confiança (confirmado/suspeita) e botão Corrigir. Inclui a aba de gargalos e upgrades |
| 3 | Hardware | ✅ | CPU (instruções, cache, virtualização, frequência efetiva, uso por thread), GPU, RAM (módulos, slots), placa-mãe/BIOS/UEFI/Secure Boot/TPM, discos, volumes, monitores, rede, USB, áudio, Bluetooth, periféricos e impressoras. Exporta JSON |
| 4 | Monitoramento | ✅ | Gráficos em tempo real, intervalo de 250 ms a 5 s, pausa, mínimo/médio/máximo, histórico de 24 h em SQLite, exportação CSV/JSON, widget flutuante, bandeja e segundo plano |
| 5 | Otimização | ✅ | Otimização Inteligente com seis perfis; mostra antes/depois/benefício/risco, faz ponto de restauração e gera relatório comparativo medido |
| 6 | Limpeza | ✅ | 8 categorias com prévia e seleção individual, exclusões, arquivos grandes, duplicados (SHA-256), antigos, Downloads, pastas vazias, envio à Lixeira e limpeza agendada |
| 7 | Modo Gamer | 🟡 | Detecta jogos de Steam, Epic, GOG, Ubisoft, Xbox, EA, Battle.net, Riot e Rockstar; jogos manuais; perfis por jogo; Booster com plano de energia e prioridade restaurados no fim; verificador de requisitos. **FPS, 1% Low e frametime não implementados** (ver abaixo) |
| 8 | Processos | ✅ | CPU, memória, GPU, E/S, fabricante, prioridade, tempo, pai, árvore, busca, filtros, encerrar com proteção, prioridade, assinatura e linha de comando sob confirmação. Uso de rede por processo: ⛔ (exige ETW) |
| 9 | Inicialização | ✅ | Run/RunOnce (HKCU/HKLM/WOW64), pastas de inicialização, tarefas de logon/boot; ativar/desativar reversível via StartupApproved. Impacto: "Não medido" |
| 10 | Serviços | ✅ | Categorias, dependências, alteração via worker, proteção de serviços críticos (modo especialista) |
| 11 | Memória RAM | ✅ | Uso, cache, memória comprometida, arquivo de paginação, maiores consumidores, crescimento (suspeita de vazamento), recomendações. Não faz "limpeza de RAM" artificial (de propósito) |
| 12 | Armazenamento | ✅ | Saúde, HDD/SSD/NVMe, SMART via worker, TRIM, otimização oficial (`defrag /O`: TRIM em SSD), mapa de ocupação por pasta e extensão, alerta de backup |
| 13 | Drivers | ✅ | Lista com versão, data, assinatura, código de erro e ID; drivers ausentes; exportação CSV; backup com `pnputil`; Windows Update; site oficial (modo especialista) |
| 14 | Internet e rede | ✅ | Latência/jitter/perda, estabilidade, DNS, velocidade (Cloudflare, sob autorização), sinal Wi-Fi, adaptadores, conexões por processo, histórico, limpar DNS, renovar IP e restaurar Winsock |
| 15 | Segurança | ✅ | Defender, antivírus de terceiros, firewall, UAC, Secure Boot, TPM, BitLocker, atualizações, reinicialização pendente, assinaturas da inicialização, serviços instalados recentemente e verificação rápida do Defender |
| 16 | Reparo do Windows | ✅ | SFC, DISM (Check/Scan/Restore/Cleanup), chkdsk /scan, 9 diagnósticos guiados e eventos explicados em linguagem simples |
| 17 | Bateria e energia | ✅ | Carga, capacidade original e atual, desgaste, ciclos, consumo, autonomia, planos de energia, relatório oficial (`powercfg /batteryreport`) e recomendações. Não altera limite de carga |
| 18 | Benchmarks | 🟡 | CPU single/multi, largura de banda e latência da RAM, disco sequencial e 4K sem cache, tempo de boot, limite térmico, cancelamento, comparação e exportação. **Teste gráfico não implementado** (sem método neutro e confiável) |
| 19 | Programas instalados | ✅ | Lista, busca, desinstalação oficial (também em lote), resíduos (vão para a Lixeira após confirmação), exportação e Winget. "Pouco utilizados": ⛔ (o Windows não fornece dado confiável) |
| 20 | Ferramentas avançadas | 🟡 | 16 ferramentas; hash, comparador, assinatura, permissões, variáveis de ambiente (com reversão), portas e USB. **Gerenciador de área de transferência não implementado** (identificado na tela); teste de microfone abre as configurações do Windows |
| 21 | Assistente IA | ✅ | Motor local por regras sobre dados reais; OpenAI, Gemini, Ollama e qualquer API compatível; ações apenas do catálogo e com confirmação; histórico salvo |
| 22 | Histórico | ✅ | Alterações, análises (evolução da pontuação), alertas e sensores (24 h, 7 dias, 30 dias) |
| 23 | Relatórios | ✅ | PDF, HTML, CSV, JSON e TXT; anonimização; campos de cliente e técnico; comparação antes/depois |
| 24 | Central de recuperação | ✅ | Valores originais, restauração individual e em lote (para no primeiro erro), ponto de restauração e operações irreversíveis identificadas |
| 25 | Configurações | ✅ | Tema, modo, inicialização com o Windows, bandeja, segundo plano, alertas, retenção, IA (chave cifrada com DPAPI), privacidade (exportar/apagar dados), manutenção agendada, exclusões e restaurar padrões |

## Distribuição e recursos para técnicos

O projeto é de código aberto (MIT) e todos os recursos são gratuitos. As edições pagas existiram na 0.2.0 e foram removidas na 0.3.0.

| Item | Estado | Observações |
|---|---|---|
| Clientes e atendimentos | ✅ | Nome, contato e observações cifrados com DPAPI; atendimentos com identificador anônimo do computador e pontuações antes/depois; relatório do cliente. Página ainda não conferida visualmente no app |
| Relatórios com logotipo e identificação do computador | ✅ | Logotipo PNG/JPG até 1 MB incorporado no HTML |
| Atualizações assinadas | ✅ | Manifesto HTTPS assinado (ECDSA P-256), SHA-256 conferido, instalação somente com confirmação. Ver [ATUALIZACOES.md](ATUALIZACOES.md) |
| Integridade dos pacotes | ✅ | SHA256SUMS na publicação; assinatura de código preparada (falta o certificado) |
| CI | ✅ | GitHub Actions: build sem avisos, testes (exceto desempenho) e pacote portátil |

## Recursos transversais

- ✅ Modo iniciante/especialista (o especialista mostra Serviços, Drivers e Ferramentas)
- ✅ Tema escuro e claro com a paleta da especificação
- ✅ Menu recolhível
- ✅ Widget flutuante e bandeja
- ✅ Alertas sustentados com intervalo mínimo entre repetições
- ✅ Manutenção agendada no Agendador de Tarefas, sem rodar durante jogos ou com bateria abaixo de 40 %
- ✅ Instância única
- ✅ Log estruturado
- ✅ Instalador Inno Setup (script) com remoção opcional de dados
- ✅ Publicação autocontida/portátil com manifesto SHA-256
- ✅ Assinatura de código preparada (`PX_SIGN_CERT_THUMBPRINT`)

## Limitações conhecidas

1. **Interface em WPF, não WinUI 3.** Ver o motivo em ARQUITETURA.md.
2. **Temperatura/consumo da CPU e ventoinhas.** Sem driver de kernel (WinRing0 foi descartado por segurança), só aparecem zonas térmicas ACPI, que em muitas placas não refletem o núcleo (nesta máquina marcam 17 °C fixos), e GPU NVIDIA via `nvidia-smi`. GPUs AMD e Intel não mostram temperatura. Alternativa futura: integrar sensores que tenham driver assinado e sem vulnerabilidades conhecidas.
3. **FPS, 1% Low e frametime** exigem captura de eventos de apresentação via ETW (método do PresentMon) e não estão implementados. Não há injeção de código, por respeito aos sistemas anticheat.
4. **Uso de rede por processo** também exige ETW. Hoje são exibidas as conexões ativas por processo.
5. **Impacto de cada item da inicialização** não é medido ("Não medido"); o tempo total de boot vem do log Diagnostics-Performance, que pode exigir administrador.
6. **SMART detalhado** (temperatura, desgaste, horas) exige administrador e depende do controlador. Muitos SSDs SATA não informam esses dados.
7. **TPM e BitLocker:** detalhes completos do TPM exigem administrador (sem elevação aparece "Presença provável").
8. **DirectX suportado / feature level** não é lido diretamente; use o relatório DxDiag em Ferramentas.
9. **Latências da RAM (CL) e canais** exigem leitura do SPD e não estão disponíveis.
10. **Atualizações pendentes do Windows Update** são inferidas pela data da última atualização e por eventos de falha; a busca completa pela API do Windows Update não foi implementada (é lenta).
11. **Benchmark gráfico** não implementado.
12. **Gerenciador de área de transferência** não implementado (identificado na interface).
13. **Assinatura de código:** os executáveis não são assinados com certificado (o projeto não tem um). O Windows SmartScreen pode avisar ao executar o instalador.
14. **Atualizações:** o aplicativo verifica o manifesto assinado, baixa o instalador, confere o SHA-256 e executa com confirmação. Falta hospedar o manifesto e o instalador (nenhuma URL foi configurada). Não há atualização silenciosa, de propósito.
15. **Idiomas:** só português; a pasta `assets/Localization` está reservada e os textos ainda estão no código.
16. **ARM64, Windows 10, Linux e macOS** não testados. O código depende de APIs do Windows.
17. **Testes de instalação/desinstalação** não foram executados (o Inno Setup não estava instalado). Operações que exigem administrador (SFC, DISM, serviços, SMART) foram implementadas, mas não executadas durante o desenvolvimento, porque pedem UAC. Teste-as primeiro em máquina virtual.
18. **Metas de desempenho** foram validadas só em uma máquina.
