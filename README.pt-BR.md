<p align="center">
  <img src="assets/icon-256.png" alt="XR Window Panels" width="112">
</p>

<h1 align="center">XR Window Panels</h1>

Camada (API layer) OpenXR que mostra janelas do Windows como painéis dentro de apps e jogos VR em Direct3D 11 e Direct3D 12 (iRacing, ACC, LMU, AMS2, Assetto Corsa EVO, DesktopXR...). Feita para levar overlays de telemetria e coaching para dentro do VR, como as linhas de acelerador e freio de uma volta de referência.

> 🇺🇸 [English version](README.md)

<p align="center">
  <img src="assets/screenshot-pt.png" alt="App de controle do XR Window Panels" width="780">
</p>

## Instalar

1. Baixe o zip mais recente em [Releases](../../releases) e extraia numa pasta.
2. Dê dois cliques em **`Install.cmd`** pelo Explorador de Arquivos e aceite o aviso de administrador.

- A camada é registrada para a máquina toda (HKLM).
- O app de controle é copiado e ganha um atalho na área de trabalho: **XR Window Panels**.

Rode o instalador pelo Explorador ou por um PowerShell normal, nunca de dentro de um app empacotado (MSIX). O Windows desvia as gravações desses apps para uma cópia privada, e os jogos não enxergam a camada.

Para remover, use **`Uninstall.cmd`**. O `config.ini` é mantido.

## App de controle (`XRWindowPanelsControl.exe`)

- **Painéis**: adicione um painel por janela. Para dar um nome próprio ao painel, clique no ✎ ao lado do nome, ou dê um duplo clique nele na lista. Sem nome, ele usa o título da janela ou, numa página web, o nome do overlay que está no endereço.
- **Janela**: escolha a janela na lista. Ela é identificada por "Título contém" e "Processo". Para janelas cujo título muda (como as abas do Chrome), apague o título e deixe só o processo.
- **Mostrar cursor do mouse**: desenha o cursor quando ele está sobre a janela. Desligado por padrão.
- **Tipo de janela** (Qualquer / Overlay / Janela normal): para apps com várias janelas de mesmo nome, como uma janela de configuração e um overlay (o FlyLap, por exemplo). A lista mostra o tipo e o tamanho de cada janela (`· overlay 840x520`), e escolher uma já preenche isso sozinho.
- **Monitor inteiro**: o topo da lista de janelas tem os seus monitores (`🖥 Monitor 1 · 3440x1440`). Escolher um espelha o monitor inteiro, começando com 15 atualizações/s. Tudo o que aparece nesse monitor vai para o VR, inclusive notificações, e se a janela de espelho do VR do jogo estiver nele você vê o VR dentro do VR.
  - Só aparecem os monitores que estendem a área de trabalho. Um monitor duplicando a tela, ou desligado nas configurações de tela do Windows, não aparece: escolha **Estender estas telas** em Configurações → Sistema → Tela.
- **Página web**: o primeiro item da lista de janelas (`🌐 Página web (endereço)…`) transforma o painel numa página web. Digite o endereço, por exemplo `localhost:8888/Dash` para um painel do SimHub, ou qualquer página `https://`.
  - O app de controle abre a página numa janela própria de navegador (WebView2, que já vem no Windows 11) fora da tela, e a camada mostra essa janela como qualquer outra. O app de controle precisa ficar aberto, como já acontece para os atalhos.
  - **Transparência**: as partes transparentes da página continuam transparentes no VR, e os fundos semitransparentes continuam semitransparentes (os overlays do SimHub, por exemplo). Os painéis web já começam com **Usar transparência da própria janela** ligada; deixe **Remover fundo** desligado.
  - **Tamanho** é a resolução da página em pixels (1280×720 por padrão; menor é mais leve). **Zoom** aumenta ou diminui o conteúdo da página.
  - A página anima no máximo nas **Atualizações/s** do painel, para um painel animado não rodar na taxa do seu monitor.
  - As páginas só abrem com um jogo VR conectado, para os painéis web ativos do perfil em uso, e ficam pausadas enquanto os painéis estão escondidos com `Ctrl+F12`. Cada página gasta uns 75 MB de memória (a primeira, uns 180 MB).
  - **Mostrar no monitor** traz a página para o seu monitor, para fazer login ou clicar nela. Logins e cookies ficam guardados em `%LOCALAPPDATA%\XRWindowPanels\WebView2`.
- **Câmera (webcam)**: o segundo item da lista de janelas (`📷 Câmera (webcam)…`) transforma o painel numa câmera, por exemplo uma apontada para a mesa, para ver teclado, button box e as mãos sem tirar o headset.
  - Escolha a **Câmera** e o **formato** (1280×720 · 60 fps por padrão, leve e rápido). A camada usa o formato mais próximo que a câmera oferece, decodificado na GPU.
    - Recortar não cria pixels: um recorte pequeno de uma imagem 1280×720 tem poucos pixels e fica pouco nítido no VR. Para um recorte pequeno, escolha um formato maior, como 3840×2160 · 30 fps (a decodificação é na GPU, então o custo de CPU é quase o mesmo). O editor de recorte mostra quantos pixels da câmera o recorte usa e oferece a troca.
  - **✂ Desenhar recorte…** abre uma foto da câmera onde você desenha, como um polígono, a parte que aparece: clique para pôr pontos, arraste um ponto para mover, clique numa linha para inserir um ponto, botão direito num ponto apaga, arraste por dentro para mover tudo. O que fica fora vira transparente no VR, e o painel encolhe para o tamanho do polígono. **Borda suave** esmaece a borda. O painel no VR acompanha cada mudança; **Cancelar** volta o recorte de antes.
    - A foto vem do jogo quando ele está usando a câmera; senão, de uma captura rápida (`capture_test.exe`, instalado junto com o app). Ela fica salva em `%LOCALAPPDATA%\XRWindowPanels\camera_snapshot.bmp`.
    - **Girar o recorte com o volante:** para uma câmera apontada para um volante que não é redondo (GT, fórmula). O recorte gira com o ângulo do volante, em volta do centro ⊕, e o painel fica com tamanho fixo (o quadrado que cobre o giro). A largura do painel continua sendo a do polígono, então ligar a opção não muda o tamanho do volante no VR.
      - Tire a foto com o volante reto e arraste o ⊕ para o centro do volante. Com o editor aberto, o contorno tracejado mostra o recorte girado pelo ângulo atual do volante: gire o volante de verdade para conferir o centro e o sentido.
      - **Rotação:** a mesma do software da base (por exemplo 900°). **Inverter:** se o recorte girar para o lado errado. **Atraso da câmera:** quanto a imagem da câmera chega atrasada (comece com 80 ms; se, numa virada rápida, o recorte girar antes da imagem, aumente; se depois, diminua).
      - O volante é lido em segundo plano pelo Raw Input, inclusive com o jogo em foco. O app escolhe sozinho a base de um fabricante conhecido (Simagic, Fanatec, Moza, Logitech, Thrustmaster, Simucube, Asetek, Cammus); **Detectar volante** escolhe o eixo que se mexer quando você girar o volante. O app de controle precisa estar aberto (pode ficar na bandeja).
      - Se o jogo muda a rotação da base por carro (por exemplo o iRacing ajustando a rotação automaticamente), ajuste a Rotação para a do carro. Com a câmera vendo o volante bem de lado, a perspectiva achata o giro e o encaixe fica menos preciso em ângulos grandes.
    - **Zoom:** a roda do mouse sobre a foto aproxima onde o ponteiro está (até 12×); os botões **−** e **+** aproximam no ponto selecionado, e o botão **%** volta a mostrar a foto inteira. Com zoom, arrastar a foto anda por ela. As **setas do teclado** movem o ponto selecionado em 1 pixel da câmera (10 com Shift).
  - **Outro recorte da mesma câmera:** o botão **+** ao lado de **Desenhar recorte…** cria um painel novo que mostra outra parte da mesma imagem, por exemplo a button box ou o teclado, enquanto o primeiro segue o volante. Cada painel tem o próprio recorte, lugar, tamanho, opacidade e opção **Mostrar**. A câmera é aberta uma vez só, então painéis com a mesma câmera usam o mesmo formato.
  - **Espelhar** inverte esquerda e direita, **Virar** inverte em cima e embaixo; os dois juntos = câmera montada de cabeça para baixo.
  - A câmera só é aberta com um jogo VR conectado e o painel ativo; desativar o painel (ou todos os painéis que usam a câmera) libera a câmera.
  - Uma câmera só pode ser usada por um programa de cada vez. Enquanto outro programa (Discord, OBS, Camo...) estiver com ela, o painel mostra **Câmera em uso por outro programa** e tenta de novo a cada poucos segundos. Enquanto o painel estiver com ela, esses programas não conseguem usá-la.
  - A câmera do próprio headset normalmente fica com o software do headset e não pode ser usada aqui.
- **O app de controle dentro do VR**: o primeiro painel é o próprio app, já ativo e com o cursor ligado, à sua direita. Use-o para ajustar tudo sem tirar o headset. Deixe o app aberto atrás do jogo (minimizado, ele vai para a bandeja e a janela some).
- **Posição**: estes botões podem ser segurados para repetir.
  - Recentralizar (este painel) e Recentralizar todos
  - Mover ▲◀▶▼
  - Maior/Menor
  - Mais perto/Mais longe
  - Inclinar/girar
  - O "Passo" escolhe entre ajuste fino, normal e grosso.
- **Aparência**: opacidade, remover cor de fundo (chroma key), transparência da própria janela.
- **Mostrar** (qualquer painel): **Sempre**, **Ao olhar para baixo** (aparece suavemente quando você inclina a cabeça mais que o ângulo escolhido abaixo do horizonte, e some quando volta a olhar para frente), **Enquanto segura o atalho** (o atalho **Mostrar enquanto segura**, por exemplo um botão do volante), ou os dois. Útil para a câmera da mesa.
- **Atualizações/s**: quantas vezes por segundo a imagem do painel é atualizada. Quanto menor, mais leve.
- O rodapé mostra se há um jogo VR conectado, e o status de cada painel aparece no VR.
- **Fechar o app não tira os painéis**: quem os desenha é a camada, dentro do jogo, então janelas, monitores e câmeras continuam no VR. Páginas web, atalhos personalizados e o recorte que gira com o volante precisam do app aberto. Para esconder tudo, aperte `Ctrl+F12`.

O app fica em português quando o Windows está em português, e em inglês nos outros idiomas. Para forçar um idioma, defina a variável de ambiente `XRWP_LANG` como `pt` ou `en`.

As mudanças aparecem no VR na hora. Ficam salvas em `%LOCALAPPDATA%\XRWindowPanels\config.ini`.

- **Lembrar posição recentralizada** (opção no grupo Posição, desligada por padrão): com ela ligada, ao recentralizar um painel, a camada salva essa posição em `anchors.ini` e a restaura na próxima vez que você abrir o jogo. Desligada, a recentralização vale só enquanto o jogo estiver aberto.
  - A posição fica no espaço STAGE do runtime, que é fixo na sala. Assim o painel volta ao mesmo lugar do cockpit mesmo que o runtime recentralize a visão.
  - Se o runtime não tiver STAGE, a camada usa o espaço LOCAL.
  - Se você refizer a configuração da sala no headset, recentralize de novo.
- **Iniciar com o Windows**: marque a opção no rodapé do app. Ele passa a abrir junto com o Windows, já minimizado na bandeja, para os atalhos funcionarem desde o começo.
  - Abrir o app de novo (pelo atalho) traz a janela que já está aberta, sem abrir uma segunda cópia.
- **Devolver o foco ao jogo** (opção no grupo Posição, desligada por padrão): quando você solta um botão de posição, o foco volta para o jogo. Alguns overlays somem quando o jogo fica em segundo plano (o Track Titan, por exemplo); com a opção ligada eles continuam aparecendo. Em jogo de tela cheia, o app de controle vai para trás do jogo.

### Perfis

Um perfil é um conjunto próprio de painéis. Use um por jogo, ou vários para o mesmo jogo (GT3 e Fórmula, por exemplo).

- **Padrão**: os painéis que você já tinha. É usado quando nenhum outro perfil combina com o jogo.
- **Novo perfil**: no menu ⋯ ao lado da lista de perfis. Se houver um jogo conectado, o perfil novo pode abrir sozinho com ele, e pode começar como cópia dos painéis atuais.
- **Copiar um painel para outro perfil**: clique nele com o botão direito na lista de painéis › **Copiar para o perfil**. Vai tudo junto: janela ou câmera, recorte, aparência, tamanho e posição, inclusive a recentralização lembrada. Se o outro perfil já tem esse painel, o app pergunta se é para trocar ou ficar com os dois. Com o jogo aberto, a cópia aparece no mesmo lugar, e não na frente da sua cabeça.
- **Jogos deste perfil** (menu ⋯): os executáveis dos jogos que escolhem este perfil sozinhos, separados por `;` (por exemplo `iRacingSim64DX11.exe`). O botão **Adicionar o jogo conectado** preenche para você.
- **Usar em todos os jogos** (menu ⋯): fixa o perfil, ignorando o jogo, até você escolher **Escolher pelo jogo** de novo. O atalho **Próximo perfil** fixa o perfil seguinte, para trocar pelo volante.
- Com um jogo conectado, o app abre o perfil em uso e marca **Em uso no jogo**. Dá para editar outro perfil também; ele vale na próxima vez que for escolhido.
- Cada perfil guarda as próprias posições de recentralização.
- Arquivos: o perfil Padrão continua no `config.ini`; os outros ficam em `%LOCALAPPDATA%\XRWindowPanels\profiles\<nome>.ini`.

### Por que não aparece?

Se nenhum jogo conecta, ou falta um painel no VR, clique em **Por que não aparece?** no rodapé. O app verifica estes pontos e diz o que fazer em cada problema:

- **Instalação**: se a camada está registrada, ligada e completa, e se há um runtime OpenXR ativo.
- **Outros programas**: se o launcher do Sim-QVFR ou uma variável de ambiente desliga a camada.
- **O jogo**: se ele está usando OpenXR, se carregou a camada, se iniciou o VR e se usa Direct3D 11 ou 12.
- **Cada painel**: programa fechado, janela minimizada ou com outro título, câmera em uso, monitor desligado, painéis escondidos com `Ctrl+F12` etc.

A verificação não lê a memória do jogo nem muda nada. **Copiar relatório** copia o resultado como texto, para pedir ajuda numa issue. Ele contém os nomes dos seus painéis e do jogo, então leia antes de publicar.

## Atalhos no jogo

Atalhos fixos da camada (funcionam mesmo sem o app aberto):

- `Ctrl+F12`: mostra/esconde os painéis. Escondidos, eles não gastam nada de GPU.
- `Ctrl+F11`: recentraliza todos os painéis na frente da cabeça.

### Atalhos personalizados: teclado, volante e button box

No app de controle, clique em **⌨ Atalhos...** e dê um duplo clique numa ação. Depois aperte a tecla (pode combinar com Ctrl, Shift ou Alt) ou o botão do volante, da button box ou do joystick.

- **Ações disponíveis**:
  - Recentralizar (selecionado / todos)
  - Mostrar/esconder todos
  - Próximo/anterior painel
  - Próximo perfil (fixa o perfil)
  - Mostrar enquanto segura (painéis com essa opção em Mostrar)
  - Ativar/desativar painel
  - Mover ▲◀▶▼, Maior/Menor, Mais perto/longe, Inclinar/girar. Esses movimentos repetem enquanto o botão estiver pressionado.
- **Qual painel se move**: as ações de movimento valem para o painel selecionado. Ao trocar de painel, ele ganha uma **borda amarela por 1,5 s no VR**, para você saber qual está selecionado.
- **Controles**: volantes, button boxes e joysticks são lidos via Raw Input (HID), sem limite de botões (bases Simagic, por exemplo, expõem mais de 100), incluindo o direcional (POV/hat). A janela de captura mostra ao vivo o que cada controle está enviando.
- **App aberto**: os atalhos funcionam com o jogo em foco, desde que o app esteja aberto. Minimizado, ele vai para a bandeja e continua funcionando.
- **Onde ficam salvos**: `%LOCALAPPDATA%\XRWindowPanels\bindings.ini`.

## Desempenho

O objetivo é que a camada quase não custe nada para o jogo:

- **Fora da thread de renderização do jogo**: buscar a janela, iniciar a captura e ler a configuração rodam em threads separadas, de baixa prioridade.
- **Captura separada do jogo**: usa um dispositivo gráfico próprio (com prioridade de GPU reduzida) e passa a imagem por uma textura compartilhada. Nada espera: se o recurso estiver ocupado, tenta de novo no frame seguinte.
- **Trabalho só quando muda**: a GPU só trabalha quando a janela muda, e no máximo nas atualizações/s configuradas (30 por padrão). Nos outros frames, o custo é só repetir o painel.
- **Estado do jogo intocado**: o estado do Direct3D do jogo é salvo e restaurado só nos frames em que há algo para desenhar.
- **Jogos em Direct3D 12**: os painéis são desenhados com um dispositivo Direct3D 11 próprio da camada e copiados para a imagem do VR na fila de GPU do jogo. As duas partes ficam em ordem por fences de GPU, então a thread de renderização do jogo nunca espera.

## Log

`%LOCALAPPDATA%\XRWindowPanels\layer.log`

## Compilar

Precisa do Visual Studio 2022 Build Tools (C++), do CMake e do git. O app de controle usa o `csc.exe` do .NET Framework, que já vem no Windows, e as DLLs do WebView2 em `third_party/webview2` (do pacote NuGet `Microsoft.Web.WebView2` da Microsoft, licença BSD).

```powershell
cmake -S . -B <pasta-curta>\build -G "Visual Studio 17 2022" -A x64
cmake --build <pasta-curta>\build --config Release
```

Use uma pasta de build com caminho curto: o MSBuild falha com caminhos acima de 260 caracteres.

Ferramenta de teste sem VR:

```powershell
capture_test --list
capture_test --config
capture_test "Google Chrome" saida.bmp
capture_test --cameras
capture_test --camera "EMEET" saida.bmp --size 1280x720 --fps 60 --crop 10,0,10,20 --mirror
capture_test --camera "EMEET" saida.bmp --mask "0.1,0.1;0.9,0.1;0.5,0.9" --feather 4
capture_test --camera "EMEET" saida.bmp --mask "0.4,0.45;0.6,0.45;0.6,0.55;0.4,0.55" --wheel 30 --pivot 0.5,0.5
```

## Limitações

- Funciona só com jogos em Direct3D 11 e Direct3D 12 (não Vulkan nem OpenGL). O log diz qual API o jogo usa.
- Não dá para interagir com o painel usando os controles de VR.

## Apoie

O XR Window Panels é gratuito e de código aberto. Se ele ajuda nas suas corridas e você quiser apoiar o projeto, qualquer ajuda é bem-vinda (o app de controle também tem um botão **☕ Buy me a coffee**):

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-FFDD00?logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/felipescarelli)
