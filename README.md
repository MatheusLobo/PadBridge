# PadBridge

Mapeador de controle leve para Windows 11, inspirado no Xpadder, que fica na bandeja do sistema.

- Lê **todos os botões** do controle via SDL3, incluindo paddles, L4/R4, gatilhos analógicos e giroscópio, quando o driver do controle informa.
- Mapeia cada botão para **teclado, mouse, mídia** (Play/Pause, volume…), **controle virtual** ou **abrir programa**, com **toque, segurar e toque duplo**.
- Emula um **Xbox 360** ou **DualShock 4** virtual via ViGEmBus.
- Usa o **HidHide** para esconder o controle físico dos jogos enquanto o virtual está ativo, evitando input duplicado.
- Mostra a **bateria** na janela e na bandeja, com um raio quando está carregando.
- Pede **administrador uma única vez** e depois inicia com o Windows direto na bandeja.

> Status: 0.3. Testado até agora com o 8BitDo Ultimate 2 Wireless. Pelo **Bluetooth**, o app recebe L4/R4, as borboletas L5/R5 e o giroscópio. Pelo dongle 2.4G (modo Xbox), o controle só envia os botões padrão.

## Instalação

Baixe o **`PadBridge-Setup.exe`** na [página de versões](https://github.com/MatheusLobo/PadBridge/releases/latest) e rode. O instalador:

- instala o PadBridge e, se faltar, baixa e instala o **.NET Desktop Runtime 10** (link oficial da Microsoft);
- na primeira vez que o app abre sem **ViGEmBus** ou **HidHide**, a tela **Atualizações** oferece instalar os dois;
- ao desinstalar, devolve o controle físico e remove a inicialização com o Windows.

Como o instalador não tem assinatura digital paga, o Windows pode mostrar "O Windows protegeu o computador". Clique em **Mais informações → Executar assim mesmo**.

Prefere sem instalar? Use um dos zips: `PadBridge-win-x64.zip` (precisa do .NET Desktop Runtime 10) ou `PadBridge-win-x64-autocontido.zip` (já traz o .NET).

### Atualizações

Botão **Atualizações** no rodapé da janela ou no menu da bandeja. O app procura sozinho uma vez por dia (dá para desligar) e mostra, para cada item, a versão instalada e a mais nova:

| Item | De onde vem | Como é conferido |
|---|---|---|
| PadBridge | Releases deste repositório | Hash SHA-256 publicado pelo GitHub. Instalado pelo setup, atualiza em silêncio e reabre; na versão zip, abre a página de download. |
| .NET Desktop Runtime | Microsoft | Hash SHA-512 publicado pela Microsoft e assinatura digital da Microsoft |
| ViGEmBus e HidHide | Releases da Nefarius no GitHub | Assinatura digital da Nefarius Software Solutions |

Se algo não confere, nada é instalado. Antes de instalar um driver, o app solta o controle virtual e mostra o físico; depois é só clicar em **Reiniciar o PadBridge**.

## Pré-requisitos

| O quê | Para quê | Link |
|---|---|---|
| Windows 10/11 x64 | — | — |
| [.NET Desktop Runtime 10](https://dotnet.microsoft.com/download/dotnet/10.0) | O instalador cuida disso. No zip normal, instale à mão; o autocontido não precisa. | — |
| **ViGEmBus 1.22** | Controle virtual (X360/DS4) | https://github.com/nefarius/ViGEmBus/releases |
| **HidHide 1.2 ou superior** | Ocultar o controle físico | https://github.com/nefarius/HidHide/releases |

O modo **Teclado e mídia** funciona sem ViGEmBus e sem HidHide.

> O ViGEmBus foi descontinuado pelo autor. Ele continua funcionando, mas não recebe mais correções.

## Como usar

1. Abra o `PadBridge.exe` e ligue o controle.
2. Escolha o **Perfil** e o modo de **Saída** no topo da janela.
3. Clique em qualquer botão no desenho ou nos grupos laterais para escolher o que ele faz.
4. Se um botão extra (L4, R4, borboletas L5/R5) aparecer como "não detectado neste modo", abra o editor dele e use **Trocar botão físico**: aperte o botão no controle e o app aprende qual entrada usar.
5. Marque **Iniciar com o Windows**. O Windows pede permissão de administrador **uma vez**. Depois disso o app sobe no logon, direto na bandeja, sem perguntar de novo.

### Camadas

Uma camada dá uma segunda função aos botões enquanto você segura outro, por exemplo L5. Acima do desenho, clique em **+ Nova camada**: ela já vem ativada por um botão livre (L5, R5, L4 ou R4) e dá para trocar em **Segurar**. Com a camada selecionada, clique nos botões para definir o que eles fazem nela. Botões em cinza fazem o mesmo que na base; **Igual à base** desfaz a ação própria de um botão. Enquanto você segura o botão da camada no controle, ela acende na barra. Os analógicos são os mesmos em todas as camadas, e cada perfil pode ter até 4 camadas.

### Perfil automático por jogo

Clique em **Programas**, ao lado do perfil, e adicione os jogos ou programas que devem usar esse perfil. Dá para escolher entre os programas abertos, digitar o nome do `.exe` ou procurar o arquivo. Quando um deles fica em primeiro plano, o PadBridge troca de perfil sozinho e mostra um selo "Automático". Ao sair dele, volta o perfil que você escolheu à mão. Cada programa pertence a um único perfil, e a troca automática pode ser desligada na mesma tela.

### Se o controle sumir (ficar preso oculto no HidHide)

O app restaura o controle sozinho ao fechar, ao mudar para o modo teclado e na próxima abertura se ele tiver sido fechado à força. Se mesmo assim precisar:

- Botão **Restaurar controle**, na janela ou no menu da bandeja.
- Atalho global **Ctrl+Alt+Shift+F12**.
- `PadBridge.exe --rescue`.
- Pelo terminal, como administrador:

  ```powershell
  & "C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe" --cloak-off
  ```

- Ou abra o **HidHide Configuration Client** e desmarque "Enable device hiding".

## Modos de saída

| Modo | Como funciona |
|---|---|
| Teclado e mídia | `SendInput` do Windows. O controle físico continua visível. |
| Xbox 360 | ViGEmBus (XInput) |
| PS4 (DualShock 4) | ViGEmBus |
| PS5 (como DualShock 4) | O ViGEmBus não tem alvo DualSense. Os jogos recebem um DS4, que aceitam normalmente. |
| Switch Pro + giroscópio (DSU) | Para emuladores: Xbox 360 virtual para os botões e servidor DSU (Cemuhook) em `127.0.0.1:26760` com giroscópio e acelerômetro |

### Giroscópio nos emuladores (DSU)

1. No PadBridge, escolha a saída **Switch Pro + giroscópio (DSU)**.
2. No emulador, ative a entrada de movimento **DSU / Cemuhook / UDP** com o servidor `127.0.0.1` e a porta `26760`. No Cemu, Ryujinx e Dolphin, isso fica nas configurações de controle.
3. Os botões podem vir tanto do Xbox 360 virtual quanto do próprio DSU.

No painel Movimento também dá para ajustar a **Sensibilidade** (0,25× a 3×) e **Calibrar**: deixe o controle parado numa mesa e clique; em 3 segundos o app mede o desvio do giroscópio e passa a descontá-lo, para a mira não andar sozinha. Se o movimento sair invertido, marque **Inverter lados** ou **Inverter cima/baixo** no painel Movimento (útil em jogos de avião). Para um ajuste fino por eixo, há `dsuGyroSign` e `dsuAccelSign` (cada eixo `1` ou `-1`) no `settings.json`. A porta fica em `dsuPort`. Não deixe dois servidores DSU abertos ao mesmo tempo, como DS4Windows ou BetterJoy: eles disputam a mesma porta.

## Onde ficam os arquivos

| Caminho | Conteúdo |
|---|---|
| `%APPDATA%\PadBridge\profiles\*.json` | Perfis (ex.: `desktop_midia.json`, `x360_padrao.json`) |
| `%APPDATA%\PadBridge\devices\*.json` | Mapa físico por modelo de controle (VID_PID) |
| `%APPDATA%\PadBridge\settings.json` | Configurações. `sdlHints` permite testar hints do SDL3. |
| `%LOCALAPPDATA%\PadBridge\padbridge.log` | Log |
| `%LOCALAPPDATA%\PadBridge\cloak_session.json` | O que o app ocultou no HidHide (para recuperar após um crash) |

## Compilar

```powershell
dotnet build PadBridge.sln
dotnet test tests/PadBridge.Mapping.Tests
dotnet publish src/PadBridge.App -c Release -o publish
```

O alvo é o .NET 10. Para compilar com o SDK do .NET 8:

```powershell
dotnet build PadBridge.sln -p:PadTfm=net8.0-windows
```

O GitHub Actions (`.github/workflows/build.yml`) compila, roda os testes e publica dois zips: normal e autocontido. Ao criar uma tag `v*`, os zips vão para uma Release.

## Estrutura

```
src/
  PadBridge.Core      modelos (perfis, slots, entradas), bateria, log, JSON
  PadBridge.Input     leitura via SDL3 numa thread dedicada
  PadBridge.Mapping   motor de mapeamento (toque/segurar/toque duplo, camadas, sticks), perfis
  PadBridge.Output    ViGEmBus (X360/DS4) e SendInput (teclado/mouse/mídia)
  PadBridge.HidHide   integração com o HidHide (CLI) e recuperação
  PadBridge.App       WPF + WPF-UI: janela, bandeja, editor, inicialização
tests/
  PadBridge.Mapping.Tests
```

## Créditos

- [SDL3](https://libsdl.org) e [SDL3-CS](https://github.com/ppy/SDL3-CS)
- [ViGEmBus / ViGEm.Client](https://github.com/nefarius/ViGEmBus) e [HidHide](https://github.com/nefarius/HidHide), de Nefarius Software Solutions
- [WPF-UI](https://github.com/lepoco/wpfui)

O desenho do controle é próprio e genérico. O projeto não usa imagens nem marcas de fabricantes.

## Licença

[MIT](LICENSE). O ViGEmBus, o HidHide e o SDL3 têm licenças próprias e são instalados ou distribuídos separadamente.
