# Multiplayer online (0.2.0)

Dois ou mais técnicos, cada um no seu aparelho, em lugares diferentes, jogando o mesmo jogo
por turnos: cada um prepara o time e marca **PRONTO**; a rodada só começa quando todos estão
prontos ("Jogador 1 PRONTO · Jogador 2 AGUARDANDO…").

## Decisões

- **Um técnico por aparelho.** O jogo online não mistura técnicos locais (hotseat).
- **O host roda o jogo.** Um dos aparelhos (computador ou Android) roda o motor de verdade
  (`Sessao`/`JogoEmCurso`); os outros são telas remotas que recebem o estado e mandam as
  decisões. Só existe um estado oficial; o que um cliente muda na cópia dele não vale.
- **Firebase gratuito como ponte.** Os aparelhos não se ligam direto (roteador, 4G/5G): todos
  falam com um Firebase Realtime Database (plano Spark, gratuito) por REST e eventos (SSE), com
  `HttpClient`, sem SDK. O Firebase só leva mensagens e o estado; não roda nada.
- **Nada de lockstep.** Rodar o motor em todos os aparelhos e sincronizar só as entradas exigiria
  determinismo exato entre plataformas (`Math.Log/Exp` no `Ext.Pow`, o leilão em `Task.Run`, o
  estado que não vai para o save) — frágil demais.

## Como uma rodada acontece

1. O motor do host chega ao **primeiro** técnico humano da rodada (`Preparar`) e para.
2. O host publica um **retrato** do jogo (os bytes do save, comprimidos, e a rodada) e abre a
   preparação para **todos ao mesmo tempo**.
3. Cada cliente abre a tela do time (`TelaEquipa`, nas duas peles e no celular) numa cópia
   local do retrato. As ações viram **comandos** para o host:
   - **Guardadas e aplicadas no gancho do time** (o motor zera o estado do jogo do time logo
     antes): a escalação final (jogadores e estado), preço do ingresso, empréstimos, estádio,
     observados, opção de leilão do técnico. Os botões de formação usam um sorteio local só para
     montar a escalação; vai a escalação pronta, e o sorteio do host não é tocado.
   - **Executadas no host na hora** (o motor está parado; uma fila no host): vender (leilão),
     renovar contrato, comprar direto. O host responde com o resultado e um retrato novo.
4. Cada um marca **PRONTO**. Com todos prontos, o motor segue: os ganchos dos outros humanos da
   rodada aplicam os comandos guardados e voltam na hora (com a conferência da escalação; um
   jogador vendido no meio sai dela).
5. A rodada é transmitida a todos (placar, lances, minuto). No fim, um retrato novo.

## Durante a rodada

- **Substituição (paralisação):** quando um técnico pede para parar o jogo e substituir,
  **o jogo para para todos** (como no jogo local). Os outros veem "Jogador 1 está fazendo
  substituições…"; o relógio volta quando ele confirma.
- **Intervalo:** é de todos ao mesmo tempo (`HostOnline.IntervaloColetivo`, 30 s): cada técnico
  abre a janela das trocas, a do host numa thread própria, para as trocas e o Continuar dos
  outros serem atendidos enquanto ela está aberta. Acaba quando todos terminam (ou no prazo);
  quem terminou vê "aguardando os outros técnicos…".
- **Lesão, goleiro expulso, batedor de pênalti:** a janela abre no aparelho do dono do time; os
  outros aguardam. Sem troca possível (substituições esgotadas, banco vazio ou, na lesão, ninguém
  no banco que possa entrar), a janela não abre e o jogo segue (`Sessao`, gancho `Substituicao`).
  Com o goleiro expulso e um goleiro no banco, a janela só fecha com ele em campo
  (`TelaSubstituicao.FaltaGoleiro`) ou no prazo: 30 s no host e 2 s antes no convidado, para as
  trocas já feitas chegarem a tempo. Acabou o prazo sem a troca: o host põe o goleiro do banco, como
  nos times do computador (sai o último titular da lista, em geral um atacante).
- **Pedido de aumento, convite para outro clube, patrocínio:** perguntados ao dono do time. O
  pedido de aumento e os leilões dos times do computador vêm **logo depois da rodada**, antes de
  os técnicos prepararem (`Mundo.Online`: a CPU prepara primeiro, depois os humanos), para nada
  chegar a quem já deu PRONTO. Antes da 1ª rodada (patrocínios do começo) o jogo vai junto com
  a pergunta, para a janela abrir no outro aparelho.
- **Leilões:** humanos nunca dão lance em jogador de outro humano (`PodeComprar`); só disputam
  leilões de times do computador. O leilão abre **para todos os técnicos ao mesmo tempo**
  (`MercadoJogo.LanceDeTodos`, lance fechado) e fica aberto até todos darem o lance ou pularem
  (ou o prazo); quem já deu o lance vê "aguardando os outros técnicos". O host registra os lances
  na ordem sorteada do motor, então o desempate não muda.
- **Troca de clube:** o aparelho segue o técnico; quem aceita um convite (ou é demitido e
  contratado por outro) passa a mandar no time novo na rodada seguinte, com um aviso.
- **Janelas do motor no host:** toda janela que o motor abre e espera (`Sessao.EsperarDialogo`)
  para o jogo de todos até fechar. Por isso, no online, ela precisa de prazo: as perguntas usam
  `ComPrazo`, e as janelas que só informam (ex.: a premiação ampliada do fim de temporada) usam
  `Sessao.ComPrazoSeOnline`, que fecha sozinha no prazo das perguntas e, no jogo local, espera o OK.
- **Janelas que só informam, nos convidados:** as demissões de técnicos, o fim de temporada (com a
  premiação das divisões e as subidas e descidas) vão também para os outros
  aparelhos: o host publica em `rodada/janela` (`HostOnline.PublicarJanela`: o tipo, os dados e o
  jogo daquele momento) e cada convidado abre a mesma janela por cima da tela que estiver
  (`JogoRemoto.MostrarJanela`), uma de cada vez, sem segurar o jogo. Janela nova desse tipo:
  publique no host e acrescente o tipo em `MostrarJanela`.
- **Tempo para responder:** cada pergunta tem um prazo (ex.: 45 s) com contagem na tela. Sem
  resposta, vale o padrão do motor: aumento aceito, sem lance, convite e patrocínio recusados,
  substituição automática, melhor batedor.
- **Quem cai:** fica AGUARDANDO; se não voltar a tempo, o time entra de férias (a CPU dirige) até
  ele voltar.
- **Sair por agora ou desistir:** ao sair, o técnico escolhe. *Por agora*: o técnico dele fica de
  férias (o computador cuida do time) e ele volta pela lista **Suas salas**, sem digitar a chave.
  *Desistir de vez*: o técnico sai do jogo e um técnico do computador assume o time.
- **Suas salas:** cada aparelho lembra as salas em que entrou; a lista mostra o nome da sala, a
  chave, o ano, a rodada, o time e a divisão (o host grava o resumo a cada rodada). O host que
  volta a um jogo cuja sala acabou a refaz com a mesma chave.
- **Jogar com um amigo:** um save single player do host vira sala por **uma sessão**. Quem entra
  assume um time da 4ª divisão; se cai ou sai por agora, o técnico dele fica de férias até ele
  voltar (na mesma sessão); se desiste, sai do jogo. Quando o host fecha o jogo, todos os amigos
  são demitidos e saem do save (um técnico do computador assume cada time), o save volta a ser um
  save single player normal e a sala é apagada. Ao fechar, o host pode também **guardar uma cópia
  como jogo online** (uma bifurcação): a cópia, com os amigos nos times deles, vira um jogo online
  normal (`data/online/<chave>`, a mesma sala e a mesma chave) e o save dele, sem os amigos, segue
  single player. Amigo demitido fica sem clube até um convite (não ganha outro técnico).

## Regras (anti-trapaça)

- Jogos online ficam numa pasta própria (`data/online/<id>/`), fora da lista de jogos locais e
  das ferramentas: **Editor de Save, Scout, Árbitros e Importar/Exportar não abrem jogo online.**
- Durante o jogo online: sem Gerenciar técnicos, sem mudar Opções/Configurações que mexem nas
  regras, sem "Sair sem salvar". As regras ficam fixas na criação.
- **Regras do jogo, não do aparelho.** Ao abrir o jogo online pela 1ª vez, o host grava as regras
  num `regras.json` ao lado do `JOGO.e98` (`TelaInicio.RegrasFixasOnline`) e, a cada abertura,
  joga com elas, mesmo que as Configurações dele tenham mudado. O `HostOnline` as publica em
  `info/opcoes` (`Sala.OpcoesJson`): a versão Retrô/Atual (limite, 5-0-5), as opções da Atual,
  o desempate, os acréscimos, as substituições e as reservas, os patrocínios e as listas dos
  estrangeiros. O convidado (`JogoRemoto.OpcoesDoJogo`) e o host que assume na troca usam essas,
  nunca as Configurações do próprio aparelho. O N, o K e a premiação vêm do save. Ficam no
  aparelho só as preferências de tela (idioma, visual, subidas e descidas...).
- **Mudar uma regra:** só na tela da sala, no cartão "Regras da sala" (`RegrasOnline`), antes de
  começar ou continuar. O host vê as regras do jogo (as do `regras.json`; num jogo novo, as das
  Configurações) e pode mudar as que não atrapalham uma temporada em andamento: as opções da
  versão Atual, os patrocínios, as substituições, as reservas, a premiação (uma marca no save,
  que `RegrasFixasOnline` troca ao abrir; vale no fim da temporada), o intervalo, os pênaltis da CPU e os estrangeiros. A versão,
  os acréscimos, as equipas por divisão e quantas sobem e descem não mudam depois da criação:
  numa sala nova a tela diz que vêm das Configurações (mudar lá e criar a sala de novo); num jogo
  continuado, que ficaram fixas. A tela publica as regras em `info/opcoes` a cada mudança
  (os convidados veem o resumo) e as passa ao jogo (`OnlineNovo.Regras`), que as grava. No modo
  amigo não há editor: o save é do host e segue as Configurações dele.
- **As Opções do jogo** (o diálogo Opções, `OpcoesDoJogo`) são de cada aparelho, mas o motor só
  roda no host. Para a escolha do host não valer pelos outros:
  - **Pênaltis dos jogos sem humanos** (cobrados um a um ou decididos na hora) mudam o resultado:
    viraram regra da sala (`penaltisCpu` em `info/opcoes`, no editor da sala).
  - **Substituições no intervalo:** o intervalo para o jogo de todos, então é regra da sala
    (`intervalo` em `info/opcoes`, no editor da sala): ligado, todos têm a janela das trocas;
    desligado, o motor nem para no intervalo. Um `regras.json` de antes desta chave usa a escolha
    do host nas Opções.
  - Essas duas ficam esmaecidas no diálogo Opções durante o jogo online ("vale a regra da sala").
  - **Demissões de técnicos:** o motor do online junta todas (`OpcoesDoJogo.NoJogoOnline`). Cada
    aparelho mostra conforme a própria escolha (`OpcoesDoJogo.Preferencias`): o host no gancho da
    `Sessao`, o convidado no `JogoRemoto.MostrarJanela` (`JanelasOnline.FiltrarChicotadas`).
  - **Sorteio da copa:** não aparece no online (`VerSorteio = 0` no motor). A animação equipa por
    equipa levava minutos com o jogo parado para todos. Nas Opções, durante o jogo online, a
    opção fica esmaecida.
  - O resto (salvar, som, lances ao lado do placar, força na pesquisa, acessibilidade, a página
    Controle) é só deste aparelho.
- **Opção nova que muda o jogo** (nas Configurações, em `Regras` ou nas `Opcoes` do motor):
  entra também aqui, senão o convidado joga com a do próprio aparelho e o jogo reaberto não a
  guarda. Atualize `Sala.OpcoesJson` e `Sala.ComOpcoesDoHost`, o `RegrasOnline` (o resumo e, se
  puder mudar com a temporada em andamento, o editor; senão, a linha "Não muda"), o teste
  `OnlineOpcoesDoHostTestes.TodasAsRegrasPelaSala` e esta seção. Preferências só de tela não
  entram.
- O cliente nunca muda o estado; só o host. A cada rodada o host publica um hash do save e a
  lista de comandos (auditoria).
- Limitação: o host tem o arquivo no aparelho; o jogo impede a edição, mas não ferramentas de
  fora.

## Firebase

- Um projeto Firebase gratuito (plano Spark), criado uma vez pelo dono do RetroFoot:
  Realtime Database + Autenticação anônima. A configuração (URL do banco e chave da Web API)
  vai no app; não é segredo — a proteção são as regras do banco.
- Estrutura: `salas/<código>/` com `info` (regras, versão, host), `jogadores/<uid>` (técnico,
  equipa, estado PRONTO/AGUARDANDO, visto por último), `retrato` (save comprimido + rodada),
  `comandos/<uid>/…`, `perguntas/<uid>`, `respostas/<uid>`, `rodada` (transmissão).
- Regras do banco: cada jogador só escreve nos próprios comandos/respostas/estado; só o host
  escreve o retrato, as perguntas e a rodada.
- **Sem login nem conta.** Entra-se numa sala só com a **chave da sala** (código de 6 letras
  que o host cria e passa aos amigos) e o nome do técnico. A "autenticação anônima" do Firebase
  é invisível: o app cria sozinho uma identidade para o aparelho (guardada nele), só para as
  regras do banco saberem quem escreve o quê.
- **Mesma versão para todos.** A sala grava a versão do jogo do host (`info/versao`, com o nome
  do jogo: "ReFoot98 0.2.6"); quem entra com outra versão é recusado com um aviso para
  atualizar (`Sala.VersaoDiferente`). O host que atualiza o jogo e reabre a sala grava a versão
  nova. Salas antigas, só com o número ("0.2.6"), comparam só o número.
- **No máximo 6 vagas por sala** — o limite de técnicos humanos do jogo. Cada vaga é um
  técnico num aparelho; com a sala cheia, ninguém mais entra.
- Retrato de ~70–230 KB por rodada, comprimido: folgado no plano gratuito.

## Quedas de rede

- **Identidade.** O `IdentidadeFirebase` só cria outra identidade quando o servidor diz que a atual
  não existe mais. Prazo esgotado, 429, 5xx ou resposta estranha são falhas passageiras: com outra
  identidade o jogador perde a vaga e o time. Um 401 "Permission denied" são as regras, não o token.
- **Host sem rede.** O motor não para: fica a última lista dos jogadores, o retrato que não foi é
  mandado de novo na preparação e o tempo sem rede não conta como ausência dos outros. Se outro
  assumiu (`/host` mudou), o motor sai como quem passou o host e o aparelho vira convidado.
- **Gravação.** A cada retrato o host grava o jogo no aparelho (`Sessao.GravarOnline`). No modo
  amigo, conforme a opção Salvar e sem os amigos.
- **O que fica no banco volta ao reconectar.** Toda ligação refeita recebe o nó inteiro de novo. Por
  isso a preparação limpa `rodada/aoVivo`, `comecou`, `prazo`, `espera` e `leilaoAberto`, e o início
  da partida leva a rodada e a instância do host (`JogoRemoto.DestaRodada`). Nó novo em `rodada` que
  abra uma tela precisa do mesmo cuidado.
- **Observar no convidado** é sempre por `_obs.Em(...)` (`Observacoes`): poucas ligações, encerradas
  todas no `JogoRemoto.Encerrar`. Na tela, use o `Post` da classe, que ignora o que chega depois.
- **Sair da sala** (`Sala.SairDaSala`): com o jogo começado ou sendo criado, o lugar fica guardado.

## Host no Android e troca de host

O Android pausa apps em segundo plano. O host no celular roda o motor num **serviço em primeiro
plano** (notificação "RetroFoot: jogo online em andamento") para não parar com a tela apagada.
O convidado usa o mesmo serviço, para não cair da sala ao trocar de app. O Android 15 limita esse
serviço a 6 h por dia em segundo plano.

E para nenhuma queda derrubar o jogo, **o host passa para outro jogador**:

- A cada rodada (no ponto em que todos preparam o time) o host publica o **retrato completo**:
  o save, a **semente do sorteio**, as opções e os comandos já recebidos. Qualquer aparelho
  consegue continuar o jogo a partir dele.
- O host manda um sinal de vida a cada poucos segundos. Se ele some (ex.: 30 s), o próximo
  jogador conectado, na ordem de entrada, **assume o host** — a troca é uma escrita condicional
  no Firebase (ETag), então dois não assumem ao mesmo tempo.
- O novo host carrega o último retrato e segue dali:
  - **queda na preparação:** nada se perde (os comandos estão no Firebase);
  - **queda no meio da rodada:** a rodada é jogada de novo a partir do retrato, com a mesma
    semente e os mesmos comandos (o resultado tende a ser o mesmo; entre plataformas diferentes
    pode variar em detalhes).
- O antigo host, ao voltar, entra como jogador comum. O host também pode **passar o host** de
  propósito (ex.: antes de sair do celular).

## Fases

0. **Bases** — `JogoEmCurso` com o estado completo (save + semente + opções); `Sessao` com
   semente fixa; uma interface de comandos do time (`IComandosEquipa`) que as telas usam: local
   chama o motor direto, remoto manda comando; transporte com duas implementações (memória, para
   testes, e Firebase); testes sem tela com o harness do Soak.
1. **MVP** — sala com código, um técnico por aparelho, retrato e preparação remota completa,
   PRONTO/AGUARDANDO, leilão/compra/renovação no host, perguntas da rodada com o padrão,
   resultados ao fim da rodada, ferramentas bloqueadas, host em qualquer aparelho (serviço no
   Android), retrato com a semente a cada rodada (a base da troca de host).
2. **Perguntas remotas** — lances em leilão, aumento, convite, patrocínio, intervalo, lesão,
   batedor, com prazo.
3. **Rodada ao vivo** — transmissão minuto a minuto e a paralisação para substituição que para
   para todos.
4. **Robustez** — troca automática e manual de host, reconexão, férias automáticas de quem
   caiu, hash por rodada.
