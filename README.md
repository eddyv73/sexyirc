**English** · [Español](README.es.md)

<p align="center">
  <img src="docs/assets/banner.png" alt="SexyIRC: modern IRC, built-in bouncer, made for the keyboard" width="100%">
</p>

# SexyIRC

SexyIRC is a desktop IRC client that looks like a modern terminal: near-black background, IBM Plex Mono,
a single accent line, and everything one shortcut away. It connects to several networks at once and ships
with its own bouncer, which can run on the same machine or on a Raspberry Pi, so when you come back you see
what was said while you were away, with the original timestamps. It is written in C# / .NET 10 with Avalonia, for macOS, Linux and Windows.

## Features

- **Modern terminal look**: a tree of networks and numbered channels, a time · nick · text grid, a status bar
  with the buffers of the active network, and four accents (green, amber, blue, pink).
- **Several networks at once**: each with its own connection; adding or editing a network does not drop the others.
- **Built-in bouncer**: `sexyirc-bouncer` stays connected for you. In *local* mode the app starts it on your
  computer (macOS and Linux); in *remote* mode you leave it running on a Pi or a server, and the app pins
  its certificate fingerprint.
- **"While you were away" history**: what the bouncer stored shows up in its own block, with the original
  timestamps ("mientras no estabas" in the app), and `[marcar leído]` ("mark as read") folds it away.
- **Protocol, visible**: modes and kicks show as readable event lines, server errors come translated, WHOIS arrives as one block,
  CTCP requests get replies, and you can ignore nicks and masks per network.
- **Ctrl+K**: a palette to jump to any channel, nick or network, run commands and change the accent.
- **Shortcuts for everything**: buffers by number, previous/next, nick list, search in buffer, add network.
- **Select and copy**: drag to select in the buffer, double-click a word, triple-click a line; copy with ⌘C / Ctrl+C
  or right-click → `copiar`, one `HH:MM <nick> text` line per message.
- **Multi-line paste**: pasting up to 5 lines sends them as separate messages, 500 ms apart; up to 50 asks first
  (`¿enviar 12 líneas en #canal?`); more than that is cancelled.
- **Desktop notifications**: a mention or a private message while the window is in the background shows a system
  notification (same rules and pace as the alert sound; `notificaciones: sí | no` in the palette).
- **Hide joins and parts**: `ocultar entradas y salidas` in the palette hides joins, parts, quits and nick changes of
  people who have not spoken in the channel in the last 10 minutes (screen only: the log keeps them).
- **Alert sound**: the system sound on mentions and private messages (at most once every 10 s; `sonido: activado | desactivado`
  in the palette).
- **Local log**: one file per channel and day in the `logs/` folder next to `networks.json`, with the last 200
  lines loaded when you open a buffer and without duplicating the bouncer history; anything sent to
  NickServ/ChanServ is never saved. In the palette: `log: …` and `abrir carpeta de logs`.
- **Jump to activity**: one shortcut takes you to the buffer with unread messages.
- **Draggable borders**: drag the borders of the tree and the nick list to resize them; double-click resets.
- **Import from Halloy**: your Halloy servers (address, TLS, SASL, channels, nick, ZNC password) show up in the
  tree on first run, without touching or duplicating the networks you already have.
- **Clickable links**: `http`, `https`, `irc` and `ircs` links open on click, and clicking a `#channel` joins it;
  right-click → `copiar enlace`.
- **Channel list**: `/list [filtro]` opens a panel with filter and sort; Enter joins the selected channel.
- **Known networks**: the add-network dialog fills server, port and TLS for popular networks, and
  `/connect host [puerto] [-tls] [-nick n] [-join #c]` joins one without saving it (`[guardar red]` saves it).
- **mIRC colours**: readable on the dark background; `colores mIRC: mostrar | quitar` in the palette toggles them.
  Logs and copied text never carry colour codes.
- **Highlight words**: `/highlight add|del|list palabra` makes extra words count as mentions.
- **Friend alerts**: `/notify add|del|list nick` tells you when a nick connects or leaves (MONITOR, or ISON every 60 s).
- **Ban list**: `/banlist [#canal]` opens a panel with the bans, and `[quitar]` removes one if you are an operator.
- **SOCKS5 proxy**: per direct network (host, port, optional user and password). The name is resolved by the
  proxy, so `.onion` addresses work with Tor. Never used for the bouncer.
- **DCC**: files and direct chat. Nothing is accepted on its own (`[aceptar] [rechazar]`); files are saved to
  `~/Downloads/SexyIRC/` without overwriting anything, passive first, no resume.
- **JavaScript scripts** (Jint): `.js` files in `scripts/`, with no access to files, network or processes; see
  [`docs/scripts.md`](docs/scripts.md).
- **Through the bouncer too**: all of this also works through the bouncer, including a v0.1.0 one.

## Screenshots

![Main window: two networks, the "mientras no estabas" block and live messages](docs/assets/screenshots/main.png)
*Two networks at once: homelab through the local bouncer and Libera.Chat directly.*

| | |
|---|---|
| ![Ctrl+K palette: typing "dev" and Enter jumps to #dev](docs/assets/screenshots/palette.gif) | ![On reconnect the bouncer history arrives; mark as read folds it](docs/assets/screenshots/history.gif) |
| *Ctrl+K → "dev" → Enter.* | *On reconnect: "mientras no estabas", and `[marcar leído]` folds it.* |
| ![Accents: green, amber, blue and pink](docs/assets/screenshots/accent.gif) | ![Search in buffer with Ctrl+F](docs/assets/screenshots/search.png) |
| *Accent green → amber → blue → pink, live.* | *Ctrl+F highlights matches; Enter / Shift+Enter to move between them.* |
| ![The open palette](docs/assets/screenshots/palette.png) | ![Network dialog on the local bouncer tab](docs/assets/screenshots/dialog.png) |
| *The palette: buffers with unread messages first.* | *Add or edit a network: direct, local bouncer or remote bouncer (tabs "[directa] [bouncer local] [bouncer remoto]").* |

![The same window with the amber accent](docs/assets/screenshots/main-amber.png)
*The amber accent ("tema: acento ámbar" in the app).*

## How the bouncer works

![The laptop asleep, the bouncer connected to IRC](docs/assets/bouncer.png)

A bouncer is a small server that stays connected to IRC in your place. SexyIRC connects to the bouncer
instead of the network: when you close the laptop, the bouncer stays in your channels and records everything;
when you return, it sends you what you missed with the original timestamps and the app shows it as "while
you were away". Each device has its own read marker, so your phone and your laptop each receive their own.

- **Local bouncer**: the app starts it on your computer. It stays connected even if you quit SexyIRC, but not
  while the computer sleeps. Not available on Windows.
- **Remote bouncer**: `sexyirc-bouncer` on a Raspberry Pi or a server, always on. `sexyirc-bouncer init` asks a
  few questions, writes the config and prints what to type in the app. The first connection shows you its
  certificate fingerprint (`sexyirc-bouncer fingerprint` prints it on the server); from then on SexyIRC
  accepts only that one.

From zero to a working Raspberry Pi bouncer in about 15 minutes, plus systemd/launchd, troubleshooting and other
clients (Halloy and friends): [`docs/bouncer.md`](docs/bouncer.md).

## Install

Download the file for your platform from [Releases](https://github.com/eddyv73/sexyirc/releases):

| Platform | File |
|---|---|
| macOS Apple Silicon | `SexyIRC-macos-arm64.zip` |
| macOS Intel | `SexyIRC-macos-x64.zip` |
| Linux x64 | `sexyirc-linux-x64.tar.gz` |
| Linux arm64 (Raspberry Pi OS 64-bit) | `sexyirc-linux-arm64.tar.gz` |
| Windows x64 | `sexyirc-windows-x64.zip` |
| Bouncer only | `sexyirc-bouncer-<linux-arm64 \| linux-x64 \| osx-arm64 \| osx-x64>.tar.gz` |

They are self-contained executables: you do not need to install .NET.

- **macOS**: unzip and move `SexyIRC.app` to Applications. Builds are signed *ad hoc* (no Apple developer
  account), so the first time Gatekeeper blocks it: **right-click → Open → Open**. On macOS 15 or later, if
  that option does not appear, open it once and then go to *System Settings → Privacy & Security → Open
  Anyway*. The local bouncer is already inside the app. The first time it connects to a bouncer or server on
  your LAN, macOS asks for *Local Network* access: allow it (or later in *System Settings → Privacy & Security →
  Local Network*), otherwise those connections fail.
- **Linux**: `tar xzf sexyirc-linux-x64.tar.gz` and run `sexyirc-linux-x64/sexyirc` (the `sexyirc-bouncer`
  next to it is the one used by local mode).
- **Windows**: unzip and run `sexyirc.exe`. Since it is not signed, SmartScreen may ask for
  *More info → Run anyway*.

If you use Halloy, its servers are imported the first time SexyIRC starts (they are not connected until you
connect them); to bring in ones you add later, use **Ctrl+K → importar redes de Halloy**.

## Build from source

You need the .NET 10 SDK.

```bash
dotnet build SexyIRC.slnx                      # everything
dotnet run --project src/SexyIRC.App           # the app
dotnet test                                    # the tests (the live homelab one is skipped without credentials)
dotnet run --project tools/SexyIRC.HeadlessTest  # the window assembled without a screen, with checks

tools/publish.sh        # self-contained binaries and release archives in binario/
tools/readme-assets.sh  # regenerates the screenshots, GIFs, banner and diagram in docs/assets/
tools/app-icon.sh       # regenerates the app icon from docs/assets/logo.png
```

```
SexyIRC.slnx
├── src/SexyIRC.Core       UI-free IRC engine: TLS connection, IRCv3 parser, SASL, channel state; bouncer config
├── src/SexyIRC.App        the Avalonia app (sexyirc)
├── src/SexyIRC.Bouncer    sexyirc-bouncer: upstream, clients, on-disk history, replay
├── tests/SexyIRC.Tests    xUnit tests
└── tools/                 publish.sh, readme-assets.sh, app-icon.sh, HeadlessTest, SmokeTest, ArtMaker (icons), GifMaker
```

## Shortcuts

| Action | macOS | Linux / Windows |
|---|---|---|
| Palette (jump, commands, accents) | ⌘K or Ctrl+K | Ctrl+K |
| Search in buffer | ⌘F or Ctrl+F | Ctrl+F |
| Go to buffer N of the active network | ⌘1 … ⌘9 | Alt+1 … Alt+9 |
| Previous / next buffer | ⌘↑ / ⌘↓ | Alt+↑ / Alt+↓ |
| Show or hide the nick list | ⌘⇧M | Alt+M |
| Add network | ⌘N | Alt+N |
| Jump to activity | ⌘J | Alt+A |
| Copy selection | ⌘C | Ctrl+C |
| Paste | ⌘V | Ctrl+V |
| Complete nick, #channel or /command | Tab | Tab |
| Previous / next line sent in the buffer | ↑ / ↓ | ↑ / ↓ |
| Scroll the buffer a page | PageUp / PageDown | PageUp / PageDown |
| Back to the newest line | ⌘End | Ctrl+End |
| Close palette or search | Esc | Esc |

On macOS the Option key is never used for shortcuts: it keeps typing characters (⌥3 is `#` on a Spanish keyboard).

## Commands

Typed in the prompt; `/help` lists them and `/help command` shows one. They are also in the Ctrl+K palette.

| Command | What it does |
|---|---|
| `/join #canal [clave]` | join a channel |
| `/part [#canal] [motivo]` | leave the channel |
| `/cycle [#canal]` | leave the channel and join it again |
| `/close` | close the channel or private chat |
| `/nick nombre` | change nick |
| `/msg destino texto` | private message (one target only) |
| `/query nick [texto]` | open a private chat |
| `/notice destino texto` | send a notice |
| `/me acción` | action |
| `/say texto` | send as is, even if it starts with / |
| `/ctcp nick comando` | send a CTCP |
| `/whois nick` | see who a nick is |
| `/names [#canal]` | list the nicks of a channel |
| `/list [filtro]` | open the channel list (filter, sort, Enter joins) |
| `/topic [#canal] [texto]` | see or change the topic |
| `/mode [destino] [modos]` | see or change modes |
| `/op nick…` | give op |
| `/deop nick…` | remove op |
| `/voice nick…` | give voice |
| `/devoice nick…` | remove voice |
| `/kick nick [motivo]` | kick from the channel |
| `/ban nick\|máscara` | ban |
| `/unban máscara` | remove a ban |
| `/banlist [#canal]` | show the channel's bans, with `[quitar]` for operators |
| `/kickban nick [motivo]` | ban and kick |
| `/invite nick [#canal]` | invite to a channel |
| `/away [motivo]` | mark yourself away; without a reason, back |
| `/back` | stop being away |
| `/ignore [nick\|máscara]` | ignore; with no argument, list |
| `/unignore nick\|máscara` | stop ignoring |
| `/notify add\|del\|list nick` | tell me when a nick comes online |
| `/highlight add\|del\|list palabra` | words that count as a mention |
| `/clear` | clear the buffer on screen |
| `/raw línea` | send a line to the server |
| `/quit [motivo]` | disconnect the network |
| `/reconnect` | disconnect and connect the network again |
| `/server [host [puerto]]` | without anything, reconnect; with a host, like `/connect` |
| `/connect host [puerto] [-tls] [-nick n] [-join #c]` | join a network without saving it (`[guardar red]` saves it) |
| `/dcc send nick ruta \| chat nick \| list \| close n \| ip [dirección]` | send a file or open a direct chat (DCC); `list`, `close`, `ip` |
| `/script load\|unload\|reload\|list [nombre]` | load, unload, reload or list JavaScript scripts (see [docs/scripts.md](docs/scripts.md)) |
| `/help [comando]` | this help |

Command arguments are shown in Spanish, as the app uses them.

Scripts are `.js` files in the `scripts/` folder, next to `networks.json`, and load when the app opens. They have no access to files, network or processes: they only see IRC events and send through the app. The guide is in [docs/scripts.md](docs/scripts.md).

**DCC shows your IP address** to the other person (that is how a direct connection works). SexyIRC asks once before the first DCC, never looks up your IP on external services, and turns DCC off on networks that use a SOCKS5 proxy. Behind NAT, set the address with `/dcc ip`.

The SOCKS5 proxy password is stored in `networks.json` (mode 600) like your other passwords. DCC listeners use a random port and do not check the remote IP (cloaked hosts), so behind NAT make SexyIRC the side that connects: sending uses passive mode first (the other side listens), and to receive ask for an active offer; otherwise forward the port by hand and set `/dcc ip`.

Through a third-party bouncer that replays history without `chathistory` batches, old DCC offers in the replay look new: they still need a click on `[aceptar]` and expire after 5 minutes.

Mode changes, kicks, bans, invites and CTCP requests show up as event lines, and the channel header shows the modes (or `(fuera del canal)` when you are not in it).

## License and credits

GPL-2.0-only, © 2026 eddyv73. See [`COPYING`](COPYING) for the license notice.

IBM Plex Mono is distributed under the SIL Open Font License 1.1 (`src/SexyIRC.App/Assets/Fonts/OFL.txt`).
The third-party components in the binaries (Tomlyn, Avalonia, SkiaSharp, IBM Plex Mono, ...) and their licenses
are listed in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md), which also ships in every release archive.
