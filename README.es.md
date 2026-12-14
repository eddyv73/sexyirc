[English](README.md) · **Español**

<p align="center">
  <img src="docs/assets/banner.png" alt="SexyIRC — IRC moderno, bouncer integrado, hecho para el teclado" width="100%">
</p>

# SexyIRC

SexyIRC es un cliente IRC de escritorio con cara de terminal moderna: fondo casi negro, IBM Plex Mono,
una sola línea de acento y todo a un atajo de distancia. Se conecta a varias redes a la vez y trae su
propio bouncer, que puede correr en la misma máquina o en una Raspberry Pi, así que al volver ves lo que
se dijo mientras no estabas, con la hora original. Está escrito en C# / .NET 10 con Avalonia, para macOS, Linux y Windows.

## Qué tiene

- **Terminal moderna**: árbol de redes y canales numerados, rejilla de hora · nick · texto, barra de estado
  con los buffers de la red activa, y cuatro acentos (verde, ámbar, azul, rosa).
- **Varias redes a la vez**: cada una con su conexión; agregar o editar una red no corta las demás.
- **Bouncer integrado**: `sexyirc-bouncer` se queda conectado por ti. En modo *local* lo arranca la app en tu
  computadora (macOS y Linux); en modo *remoto* lo dejas corriendo en una Pi o un servidor, y la app fija
  la huella de su certificado.
- **Historial "mientras no estabas"**: lo que el bouncer guardó aparece en un bloque aparte, con la hora
  original, y `[marcar leído]` lo pliega.
- **Protocolo a la vista**: modos y expulsiones como líneas legibles, errores del servidor traducidos, WHOIS en bloque,
  respuestas CTCP y ignorados por red (nicks y máscaras).
- **Ctrl+K**: una paleta para saltar a cualquier canal, nick o red, correr comandos y cambiar el acento.
- **Atajos para todo**: buffers por número, anterior/siguiente, lista de nicks, buscar en el buffer, agregar red.
- **Seleccionar y copiar**: arrastra para seleccionar en el buffer, doble clic una palabra, triple clic una línea;
  copia con ⌘C / Ctrl+C o clic derecho → `copiar`, una línea `HH:MM <nick> texto` por mensaje.
- **Pegado de varias líneas**: pegar hasta 5 líneas las envía como mensajes separados, cada 500 ms; hasta 50
  pregunta antes (`¿enviar 12 líneas en #canal?`); más de eso se cancela.
- **Notificaciones de escritorio**: una mención o un privado con la ventana en segundo plano muestra una notificación
  del sistema (mismas reglas y ritmo que el sonido; `notificaciones: sí | no` en la paleta).
- **Ocultar entradas y salidas**: `ocultar entradas y salidas` en la paleta oculta entradas, salidas, desconexiones y
  cambios de nick de quien no habló en el canal en los últimos 10 minutos (solo en pantalla: el log los guarda).
- **Sonido de alerta**: el sonido del sistema en menciones y privados (como máximo cada 10 s; `sonido: activado | desactivado`
  en la paleta).
- **Log local**: un archivo por canal y día en la carpeta `logs/` junto a `networks.json`, con las últimas 200
  líneas al abrir un buffer y sin duplicar el historial del bouncer; nunca se guarda lo enviado a
  NickServ/ChanServ. En la paleta: `log: …` y `abrir carpeta de logs`.
- **Saltar a actividad**: un atajo te lleva al buffer con mensajes sin leer.
- **Bordes arrastrables**: arrastra los bordes del árbol y de la lista de nicks para cambiar su ancho; doble clic lo restablece.
- **Importación desde Halloy**: tus servidores de Halloy (dirección, TLS, SASL, canales, nick, contraseña de ZNC)
  aparecen en el árbol la primera vez, sin tocar ni duplicar las redes que ya tienes.
- **Enlaces clicables**: los enlaces `http`, `https`, `irc` e `ircs` se abren con un clic, y un clic en un
  `#canal` entra a él; clic derecho → `copiar enlace`.
- **Lista de canales**: `/list [filtro]` abre un panel con filtro y orden; Enter entra al canal elegido.
- **Redes conocidas**: el diálogo de agregar red rellena servidor, puerto y TLS de las redes populares, y
  `/connect host [puerto] [-tls] [-nick n] [-join #c]` entra a una sin guardarla (`[guardar red]` la guarda).
- **Colores mIRC**: legibles sobre el fondo oscuro; `colores mIRC: mostrar | quitar` en la paleta los activa o quita.
  El log y el texto copiado nunca llevan códigos de color.
- **Palabras resaltadas**: `/highlight add|del|list palabra` hace que más palabras cuenten como mención.
- **Aviso de amigos**: `/notify add|del|list nick` te avisa cuando un nick se conecta o se va (MONITOR, o ISON cada 60 s).
- **Lista de bans**: `/banlist [#canal]` abre un panel con los bans, y `[quitar]` quita uno si eres operador.
- **Proxy SOCKS5**: por red directa (host, puerto, usuario y contraseña opcionales). El nombre se resuelve en el
  proxy, así funciona `.onion` con Tor. Nunca se usa para el bouncer.
- **DCC**: archivos y chat directo. Nada se acepta solo (`[aceptar] [rechazar]`); los archivos se guardan en
  `~/Downloads/SexyIRC/` sin sobrescribir nada, pasivo primero, sin reanudar.
- **Scripts en JavaScript** (Jint): archivos `.js` en `scripts/`, sin acceso a archivos, red ni procesos; mira
  [`docs/scripts.md`](docs/scripts.md).
- **También con el bouncer**: todo esto funciona también a través del bouncer, incluido uno de v0.1.0.

## Capturas

![Ventana principal: dos redes, el bloque "mientras no estabas" y en vivo](docs/assets/screenshots/main.png)
*Dos redes a la vez: homelab por el bouncer local y Libera.Chat directo.*

| | |
|---|---|
| ![Paleta Ctrl+K: escribir "dev" y Enter salta a #dev](docs/assets/screenshots/palette.gif) | ![Al reconectar llega el historial del bouncer; marcar leído lo pliega](docs/assets/screenshots/history.gif) |
| *Ctrl+K → "dev" → Enter.* | *Al reconectar: "mientras no estabas", y `[marcar leído]` lo pliega.* |
| ![Acentos: verde, ámbar, azul y rosa](docs/assets/screenshots/accent.gif) | ![Buscar en el buffer con Ctrl+F](docs/assets/screenshots/search.png) |
| *Acento verde → ámbar → azul → rosa, en vivo.* | *Ctrl+F resalta las coincidencias; Enter / Shift+Enter para moverse.* |
| ![La paleta abierta](docs/assets/screenshots/palette.png) | ![Diálogo de red en la pestaña bouncer local](docs/assets/screenshots/dialog.png) |
| *La paleta: primero lo que tiene mensajes sin leer.* | *Agregar o editar una red: directa, bouncer local o bouncer remoto.* |

![La misma ventana con el acento ámbar](docs/assets/screenshots/main-amber.png)
*El acento ámbar.*

## Cómo funciona el bouncer

![La laptop dormida, el bouncer conectado a IRC](docs/assets/bouncer.png)

Un bouncer es un pequeño servidor que se queda conectado a IRC en tu lugar. SexyIRC se conecta al bouncer en
vez de a la red: cuando cierras la laptop, el bouncer sigue en los canales y guarda todo; cuando vuelves, te
manda lo que te perdiste con la hora original y la app lo muestra como "mientras no estabas". Cada
dispositivo tiene su propia marca de lectura, así que el teléfono y la laptop reciben cada uno lo suyo.

- **Bouncer local**: la app lo arranca en tu computadora. Sigue conectado aunque cierres SexyIRC, pero no
  mientras la computadora duerme. No está disponible en Windows.
- **Bouncer remoto**: `sexyirc-bouncer` en una Raspberry Pi o un servidor, siempre encendido. `sexyirc-bouncer
  init` hace unas preguntas, escribe la config e imprime lo que hay que poner en la app. La primera conexión te
  muestra la huella de su certificado (`sexyirc-bouncer fingerprint` la imprime en el servidor); desde ahí
  SexyIRC solo acepta ese.

De cero a un bouncer funcionando en una Raspberry Pi en unos 15 minutos, más systemd/launchd, solución de
problemas y otros clientes (Halloy y compañía): [`docs/bouncer.md`](docs/bouncer.md) (en inglés).

## Instalar

Baja el archivo de tu plataforma desde [Releases](https://github.com/eddyv73/sexyirc/releases):

| Plataforma | Archivo |
|---|---|
| macOS Apple Silicon | `SexyIRC-macos-arm64.zip` |
| macOS Intel | `SexyIRC-macos-x64.zip` |
| Linux x64 | `sexyirc-linux-x64.tar.gz` |
| Linux arm64 (Raspberry Pi OS 64-bit) | `sexyirc-linux-arm64.tar.gz` |
| Windows x64 | `sexyirc-windows-x64.zip` |
| Solo el bouncer | `sexyirc-bouncer-<linux-arm64 \| linux-x64 \| osx-arm64 \| osx-x64>.tar.gz` |

Son ejecutables autocontenidos: no hace falta instalar .NET.

- **macOS**: descomprime y mueve `SexyIRC.app` a Aplicaciones. Los builds están firmados *ad hoc* (sin cuenta
  de desarrollador de Apple), así que la primera vez Gatekeeper lo frena: **clic derecho → Abrir → Abrir**.
  En macOS 15 o posterior, si no aparece la opción, ábrelo una vez y después ve a *Ajustes del Sistema →
  Privacidad y seguridad → Abrir igualmente*. El bouncer local ya viene dentro de la app. La primera vez que se
  conecta a un bouncer o servidor de tu red local, macOS pide acceso a la *Red local*: permítelo (o después en
  *Ajustes del Sistema → Privacidad y seguridad → Red local*); si no, esas conexiones fallan.
- **Linux**: `tar xzf sexyirc-linux-x64.tar.gz` y ejecuta `sexyirc-linux-x64/sexyirc` (el `sexyirc-bouncer`
  de al lado es el del modo local).
- **Windows**: descomprime y ejecuta `sexyirc.exe`. Como no está firmado, SmartScreen puede pedir
  *Más información → Ejecutar de todas formas*.

Si usas Halloy, sus servidores se importan la primera vez que arranca SexyIRC (no se conectan hasta que tú los
conectes); para traer los que agregues después, usa **Ctrl+K → importar redes de Halloy**.

## Compilar desde el código

Hace falta el SDK de .NET 10.

```bash
dotnet build SexyIRC.slnx                      # todo
dotnet run --project src/SexyIRC.App           # la app
dotnet test                                    # las pruebas (la de homelab en vivo se salta sin credenciales)
dotnet run --project tools/SexyIRC.HeadlessTest  # la ventana armada sin pantalla, con chequeos

tools/publish.sh        # binarios autocontenidos y archivos de release en binario/
tools/readme-assets.sh  # regenera las capturas, GIFs, banner y diagrama de docs/assets/
tools/app-icon.sh       # regenera el ícono de la app desde docs/assets/logo.png
```

```
SexyIRC.slnx
├── src/SexyIRC.Core       motor IRC sin UI: conexión TLS, parser IRCv3, SASL, estado de canales; config del bouncer
├── src/SexyIRC.App        la app Avalonia (sexyirc)
├── src/SexyIRC.Bouncer    sexyirc-bouncer: upstream, clientes, historial en disco, replay
├── tests/SexyIRC.Tests    pruebas xUnit
└── tools/                 publish.sh, readme-assets.sh, app-icon.sh, HeadlessTest, SmokeTest, ArtMaker (íconos), GifMaker
```

## Atajos

| Acción | macOS | Linux / Windows |
|---|---|---|
| Paleta (saltar, comandos, acentos) | ⌘K o Ctrl+K | Ctrl+K |
| Buscar en el buffer | ⌘F o Ctrl+F | Ctrl+F |
| Ir al buffer N de la red activa | ⌘1 … ⌘9 | Alt+1 … Alt+9 |
| Buffer anterior / siguiente | ⌘↑ / ⌘↓ | Alt+↑ / Alt+↓ |
| Mostrar u ocultar la lista de nicks | ⌘⇧M | Alt+M |
| Agregar red | ⌘N | Alt+N |
| Saltar a actividad | ⌘J | Alt+A |
| Copiar la selección | ⌘C | Ctrl+C |
| Pegar | ⌘V | Ctrl+V |
| Completar nick, #canal o /comando | Tab | Tab |
| Línea enviada anterior / siguiente del buffer | ↑ / ↓ | ↑ / ↓ |
| Desplazar el buffer una página | RePág / AvPág | RePág / AvPág |
| Volver a la última línea | ⌘Fin | Ctrl+Fin |
| Cerrar paleta o búsqueda | Esc | Esc |

En macOS la tecla Option nunca se usa para atajos: sigue escribiendo caracteres (⌥3 es `#` en un teclado español).

## Comandos

Se escriben en el prompt; `/help` los lista y `/help comando` muestra uno. También están en la paleta Ctrl+K.

| Comando | Qué hace |
|---|---|
| `/join #canal [clave]` | entrar a un canal |
| `/part [#canal] [motivo]` | salir del canal |
| `/cycle [#canal]` | salir y volver a entrar al canal |
| `/close` | cerrar el canal o privado |
| `/nick nombre` | cambiar de apodo |
| `/msg destino texto` | mensaje privado (un solo destino) |
| `/query nick [texto]` | abrir un privado |
| `/notice destino texto` | enviar un aviso |
| `/me acción` | acción |
| `/say texto` | enviar tal cual, aunque empiece con / |
| `/ctcp nick comando` | enviar un ctcp |
| `/whois nick` | ver quién es un nick |
| `/names [#canal]` | ver los nicks de un canal |
| `/list [filtro]` | ver la lista de canales |
| `/topic [#canal] [texto]` | ver o cambiar el tema |
| `/mode [destino] [modos]` | ver o cambiar modos |
| `/op nick…` | dar op |
| `/deop nick…` | quitar op |
| `/voice nick…` | dar voz |
| `/devoice nick…` | quitar voz |
| `/kick nick [motivo]` | echar del canal |
| `/ban nick\|máscara` | banear |
| `/unban máscara` | quitar un ban |
| `/banlist [#canal]` | ver los bans del canal |
| `/kickban nick [motivo]` | banear y echar |
| `/invite nick [#canal]` | invitar a un canal |
| `/away [motivo]` | marcarte ausente; sin motivo, volver |
| `/back` | dejar de estar ausente |
| `/ignore [nick\|máscara]` | ignorar; sin nada, lista |
| `/unignore nick\|máscara` | dejar de ignorar |
| `/notify add\|del\|list nick` | avisar cuando un nick se conecta |
| `/highlight add\|del\|list palabra` | palabras que cuentan como mención |
| `/clear` | vaciar el buffer en pantalla |
| `/raw línea` | enviar una línea al servidor |
| `/quit [motivo]` | desconectar la red |
| `/reconnect` | desconectar y volver a conectar la red |
| `/server [host [puerto]]` | sin nada, reconectar; con host, como `/connect` |
| `/connect host [puerto] [-tls] [-nick n] [-join #c]` | conectar sin guardar la red |
| `/dcc send nick ruta \| chat nick \| list \| close n \| ip [dirección]` | archivos y chat directo (dcc) |
| `/script load\|unload\|reload\|list [nombre]` | scripts en javascript |
| `/help [comando]` | esta ayuda |

Los scripts son archivos `.js` en la carpeta `scripts/`, junto a `networks.json`, y se cargan al abrir la app. No tienen acceso a archivos, red ni procesos: solo ven los eventos de IRC y envían a través de la app. La guía (en inglés) está en [docs/scripts.md](docs/scripts.md).

**DCC muestra tu dirección IP** a la otra persona (así funciona una conexión directa). SexyIRC pregunta una vez antes del primer DCC, nunca consulta servicios externos para saber tu IP y desactiva DCC en las redes con proxy SOCKS5. Detrás de NAT, indica la dirección con `/dcc ip`.

La contraseña del proxy SOCKS5 se guarda en `networks.json` (modo 600) igual que las demás contraseñas. Los listeners DCC usan un puerto aleatorio y no comprueban la IP remota (los hosts con cloak), así que tras NAT conviene que SexyIRC sea quien conecta: al enviar usa primero el modo pasivo (escucha la otra parte) y para recibir pide una oferta activa; si no, reenvía el puerto a mano y fija `/dcc ip`.

Con un bouncer de terceros que reenvía el historial sin lotes `chathistory`, las ofertas DCC antiguas del historial parecen nuevas: igualmente hay que pulsar `[aceptar]` y caducan a los 5 minutos.

Los cambios de modo, expulsiones, bans, invitaciones y peticiones CTCP salen como líneas de evento, y la cabecera del canal muestra los modos (o `(fuera del canal)` si no estás dentro).

## Licencia y créditos

GPL-2.0-only, © 2026 eddyv73. Ver [`COPYING`](COPYING) para el aviso de licencia.

IBM Plex Mono se distribuye bajo la SIL Open Font License 1.1 (`src/SexyIRC.App/Assets/Fonts/OFL.txt`).
Los componentes de terceros de los binarios (Tomlyn, Avalonia, SkiaSharp, IBM Plex Mono, ...) y sus licencias
están en [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md), que también va en cada archivo de la release.
