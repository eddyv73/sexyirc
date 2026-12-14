# sexyirc-bouncer

`sexyirc-bouncer` is a small IRC bouncer (BNC). It stays connected to your networks around the
clock, keeps the history while your clients are away, and replays what you missed, with the original
time, the next time a client connects. It is a single self-contained executable for Linux and macOS
(no .NET install needed), and it is the same binary that SexyIRC uses for its "local bouncer" mode.

## Quick start: a Raspberry Pi in 15 minutes

Everything below is typed on the Pi (over `ssh`), except step 5.

### 1. Check the system

```bash
uname -m
```

It must print `aarch64`, which means a **64-bit** Raspberry Pi OS (a Pi 3, 4, 5 or Zero 2 W can run it).
`armv7l` means a 32-bit system: the bouncer will not start there (`Exec format error`); install the 64-bit
Raspberry Pi OS first. On a PC or a server `x86_64` is fine too: use `linux-x64` instead of `linux-arm64` below.

### 2. Download and install

```bash
cd /tmp
curl -LO https://github.com/eddyv73/sexyirc/releases/latest/download/sexyirc-bouncer-linux-arm64.tar.gz
tar xzf sexyirc-bouncer-linux-arm64.tar.gz
sudo install -m 755 sexyirc-bouncer-linux-arm64/sexyirc-bouncer /usr/local/bin/sexyirc-bouncer
sexyirc-bouncer --help
```

It is a single self-contained file: no .NET to install.

### 3. Create the config

```bash
sexyirc-bouncer init
```

It asks, with a default in brackets (Enter keeps it):

- where to listen: `0.0.0.0` (every interface) and port `6697`;
- the bouncer user and password (the password is hidden and asked twice; only its hash is stored);
- your first network: server (e.g. `irc.libera.chat`), port, TLS, a short name (e.g. `libera`), your nick, the
  channels to join and, if the network uses it, your SASL account and password.

It writes `~/.config/sexyirc-bouncer/bouncer.json` (mode 600), creates the bouncer's certificate and ends with
what to type in the app:

```
Fingerprint: 3F:A1:…:9C

In SexyIRC: + agregar red (Alt+N / Cmd+N), tab [bouncer remoto]:
  host:        raspberrypi.local  or  192.168.1.20
  port:        6697
  user:        nova/libera@laptop   ("laptop": any name for that device)
  password:    the bouncer password you just chose
  fingerprint: 3F:A1:…:9C
```

Keep that output at hand; `sexyirc-bouncer fingerprint` prints the fingerprint again at any time.
`init` never overwrites an existing config unless you add `--force` (which keeps the certificate, so paired
clients keep working). Without a terminal, give the answers as flags (`sexyirc-bouncer --help` lists them) and
the passwords on standard input, one per line:

```bash
printf '%s\n' "$BOUNCER_PASSWORD" | sexyirc-bouncer init --defaults --user nova --host irc.libera.chat --channels '#lobby'
```

### 4. Run it as a service

This creates the systemd unit for your user and starts the bouncer now and on every boot:

```bash
sudo tee /etc/systemd/system/sexyirc-bouncer.service >/dev/null <<EOF
[Unit]
Description=sexyirc-bouncer IRC bouncer
Wants=network-online.target
After=network-online.target

[Service]
User=$USER
ExecStart=/usr/local/bin/sexyirc-bouncer run --config $HOME/.config/sexyirc-bouncer/bouncer.json
ExecReload=/bin/kill -HUP \$MAINPID
Restart=always
RestartSec=5
# Exit code 2 = bad configuration: restarting will not help until the file is fixed.
RestartPreventExitStatus=2

[Install]
WantedBy=multi-user.target
EOF
sudo systemctl daemon-reload
sudo systemctl enable --now sexyirc-bouncer
systemctl status sexyirc-bouncer
```

`journalctl -u sexyirc-bouncer -f` shows the log (connections, joins, errors).
After editing `bouncer.json`, apply it without dropping anything that did not change:

```bash
sudo systemctl reload sexyirc-bouncer
```

### 5. Connect SexyIRC

In the app: **+ agregar red** (Alt+N / ⌘N) → tab **[bouncer remoto]**, and fill in the host, port, user and
password that `init` printed. On the first connection SexyIRC shows the bouncer's fingerprint: accept it only if
it is the one `init` printed (or `sexyirc-bouncer fingerprint` prints). Done: close the laptop, and next time you
get what you missed in the "mientras no estabas" block.

Give every device its own name after the `@` (`nova/libera@laptop`, `nova/libera@phone`): each one then gets
exactly what it missed. One entry per network: `nova/oftc@laptop` for a second network once it is in the config.

### Other machines

- **Linux x64**: the same steps with `sexyirc-bouncer-linux-x64.tar.gz` and the folder `sexyirc-bouncer-linux-x64/`.
- **macOS**: `sexyirc-bouncer-osx-arm64.tar.gz` (Apple Silicon) or `sexyirc-bouncer-osx-x64.tar.gz` (Intel), the
  same `tar` / `sudo install` / `init`, then the launchd agent below instead of systemd. A binary downloaded from
  the internet may be quarantined: `xattr -d com.apple.quarantine /usr/local/bin/sexyirc-bouncer`.

## Troubleshooting

| Symptom | What to do |
|---------|------------|
| `Exec format error` when running it | Wrong build for the system. On a Pi `uname -m` must say `aarch64` (64-bit Raspberry Pi OS); on a PC `x86_64` needs `linux-x64`. |
| The app says the password or user is wrong (the bouncer answers `Invalid credentials`) | The user is `<user>/<network>@<device>`, with the bouncer's `user` and a network `name` from `bouncer.json`; the password is the bouncer's (not the network's). To set a new one: `sexyirc-bouncer hash-password`, paste the hash into `passwordHash`, then `sudo systemctl reload sexyirc-bouncer`. |
| `Unknown network …` | The part between `/` and `@` must be a network `name` in `bouncer.json` (case-insensitive). |
| The app warns that the bouncer's fingerprint changed | Expected only if you reinstalled the bouncer or deleted `bouncer.pfx`. Compare with `sexyirc-bouncer fingerprint` on the server; if it matches, use **[olvidar huella]** in the network dialog and connect again to accept the new one. If you changed nothing, do not accept it: something else is answering. |
| The app cannot reach the bouncer (time-out or refused) | On the server: `systemctl status sexyirc-bouncer` and `journalctl -u sexyirc-bouncer`; `listen.address` must be `0.0.0.0` (not `127.0.0.1`); a firewall must allow the port (`sudo ufw allow 6697/tcp`). From the laptop try the IP instead of `raspberrypi.local`: `nc -vz 192.168.1.20 6697`. |
| `cannot start: Address already in use` | Another program uses the port: `sudo ss -ltnp 'sport = :6697'`. Pick another `listen.port` and `sudo systemctl restart sexyirc-bouncer` (a listen change needs a restart, not a reload). The app's local bouncer does this by itself: it moves to the next free port from 6698 to 6710 and says so. |
| macOS: the bouncer on the LAN fails (`No route to host`) while the internet works | SexyIRC has no *Local Network* permission: *System Settings → Privacy & Security → Local Network* → turn on SexyIRC, then connect again. |
| `[bouncer] libera desconectada, reconectando… (último error: …)` | The bouncer cannot reach that IRC server; the reason is in the notice and in `journalctl`. It keeps retrying (1 s, 2 s, 4 s … up to 5 minutes). |
| A reload did not change anything | `journalctl -u sexyirc-bouncer` says `reload failed, keeping the current config: …`. Fix the file and reload again. |

## Reference

### Building it yourself

```bash
tools/publish.sh
```

This produces `binario/bouncer/<rid>/sexyirc-bouncer` for `linux-arm64` (Raspberry Pi OS 64-bit),
`linux-x64`, `osx-arm64` (Apple Silicon) and `osx-x64` (Intel Mac). The SexyIRC app builds in `binario/`
carry the matching `sexyirc-bouncer` next to the app executable (`Contents/MacOS/` inside the `.app`), and
`binario/release/` holds the archives uploaded to a GitHub release (each `sexyirc-bouncer-<rid>.tar.gz` holds a
`sexyirc-bouncer-<rid>/` folder with the binary, `COPYING` and `THIRD-PARTY-NOTICES.md`).

To build just one bouncer by hand:

```bash
dotnet publish src/SexyIRC.Bouncer -c Release -r linux-arm64 -o binario/bouncer/linux-arm64
```

### Configuration

Default path: `~/.config/sexyirc-bouncer/bouncer.json` (or `--config <path>`). `init` writes it; you can also
write or edit it by hand. Keep it private (`init` already does): it holds the networks' SASL passwords in clear
text:

```bash
chmod 600 ~/.config/sexyirc-bouncer/bouncer.json
```

Example:

```json
{
  "listen": { "address": "0.0.0.0", "port": 6697 },
  "user": "nova",
  "passwordHash": "<output of: sexyirc-bouncer hash-password>",
  "retentionDays": 30,
  "networks": [
    {
      "name": "homelab",
      "host": "homelab", "port": 6697, "tls": true,
      "allowInvalidCertificate": true,
      "nick": "nova", "user": "nova", "realName": "nova",
      "sasl": { "account": "nova", "password": "..." },
      "channels": ["#lobby"]
    }
  ]
}
```

`hash-password` reads the password without echo when run in a terminal, or from standard input when
piped (`printf '%s\n' "$PASS" | sexyirc-bouncer hash-password`). Only the hash goes into the config.

| Field | Meaning |
|-------|---------|
| `listen.address` / `listen.port` | Where clients connect (TLS). `0.0.0.0` = every IPv4 interface, `::` = IPv4 + IPv6, `127.0.0.1` = this machine only. |
| `user` / `passwordHash` | Credentials clients log in with. |
| `retentionDays` | History older than this is deleted (checked at start and every hour). Default 30. |
| `newClientBacklog` | Lines per conversation replayed to a client that has never connected before. Default 200. |
| `networks[]` | One upstream connection each (at least one). `allowInvalidCertificate` accepts a self-signed network certificate; `sasl` is optional; `channels` are joined on connect. |

Channels you join or part from a client are remembered in `state.json` and survive restarts; the
effective list is the config's `channels` plus joined minus parted.

**Applying changes**: `SIGHUP` (`sudo systemctl reload sexyirc-bouncer`, or `kill -HUP <pid>`) re-reads the file
in place. Networks that did not change stay connected; changed ones reconnect; added ones connect; removed ones
get a `QUIT`. `user`, `passwordHash`, `retentionDays` and `newClientBacklog` apply right away (to new logins).
Only a `listen` change needs a restart. A file with an error is rejected and the running config is kept (the log
says `reload failed, keeping the current config: …`).

Files next to the config: `bouncer.pfx` (the listener's self-signed certificate, created by `init` or on first
run), `state.json`, `history/` (one plain-text file per network/conversation/day) and `bouncer.pid` while running.

### Running it by hand

```bash
sexyirc-bouncer run          # "run" is the default; add --config <path> for another file
```

On start it prints:

```
Fingerprint: 3F:A1:…:9C
Listening on 0.0.0.0:6697
[homelab] connecting
[homelab] joined #lobby
```

The fingerprint is how clients verify they are talking to your bouncer.
`SIGTERM` or Ctrl+C shut it down cleanly: state is saved, each network gets
`QUIT :sexyirc-bouncer shutting down`, the pid file is removed, exit code 0.
A configuration error prints a message to stderr and exits with code 2.

### Start on login: launchd (macOS)

`~/Library/LaunchAgents/dev.sexyirc.bouncer.plist` (replace `nova` with your user and
the binary path with wherever you put it):

```xml
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>dev.sexyirc.bouncer</string>
  <key>ProgramArguments</key>
  <array>
    <string>/usr/local/bin/sexyirc-bouncer</string>
    <string>run</string>
    <string>--config</string>
    <string>/Users/nova/.config/sexyirc-bouncer/bouncer.json</string>
  </array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>StandardOutPath</key><string>/Users/nova/.config/sexyirc-bouncer/bouncer.log</string>
  <key>StandardErrorPath</key><string>/Users/nova/.config/sexyirc-bouncer/bouncer.log</string>
</dict>
</plist>
```

```bash
launchctl bootstrap gui/$(id -u) ~/Library/LaunchAgents/dev.sexyirc.bouncer.plist
launchctl kill HUP gui/$(id -u)/dev.sexyirc.bouncer     # reload the config
launchctl bootout gui/$(id -u)/dev.sexyirc.bouncer      # stop (sends SIGTERM)
```

## Connecting a client

The login name picks the network and, optionally, names the device: `<user>/<network>@<client>`,
e.g. `nova/homelab@laptop`. Without `@<client>` the client is `default`. Each client name has its
own "last delivered" mark, so give every device its own name — the phone and the laptop then each get
exactly what they missed. Authenticate with the bouncer password through SASL PLAIN, or with `PASS` (the login name then goes
in the `USER` username).
Messages a client sends are relayed to the other connected clients; a client's `QUIT` never reaches
the network (closing the laptop does not take you off IRC).

### SexyIRC

Open the network dialog (**+ agregar red** — "add network" —, Alt+N / ⌘N, or edit a network) and pick the
**[bouncer remoto]** ("remote bouncer") tab: the bouncer's address and port, user `nova/homelab@laptop` and the bouncer
password. On the first connection SexyIRC shows the bouncer's certificate fingerprint: accept it only if
it matches what `sexyirc-bouncer fingerprint` prints on the server (the same as the `Fingerprint:` line of the log). From then on SexyIRC accepts only that
certificate (the dialog shows the pinned fingerprint). Missed messages appear with their original time
in a "mientras no estabas" ("while you were away") block; `[marcar leído]` ("mark as read") folds it.

The **[bouncer local]** ("local bouncer") tab (macOS and Linux) needs none of this: SexyIRC runs the `sexyirc-bouncer` that
ships next to it, with its own config in `~/.config/sexyirc-bouncer-local/`, listening on `127.0.0.1`. It
keeps the networks connected after you close the app, but not while the computer sleeps. It listens on port
6698; if another program already uses it, the app picks the next free port up to 6710 and says so in the server
buffer. When no network uses the local bouncer any more (removed, or switched to [directa]), the app stops it.

### Halloy

`config.toml`:

```toml
[servers.homelab]
nickname = "nova"
server = "raspberrypi.local"
port = 6697
use_tls = true
# The bouncer's certificate is self-signed; see the fingerprint check below.
dangerously_accept_invalid_certs = true

[servers.homelab.sasl.plain]
username = "nova/homelab@halloy"
password = "<bouncer password>"
```

Halloy cannot pin a fingerprint, so check once by hand that it is your bouncer answering — the output
must match the bouncer's `Fingerprint:` line:

```bash
openssl s_client -connect raspberrypi.local:6697 </dev/null 2>/dev/null \
  | openssl x509 -noout -fingerprint -sha256
```

Any other IRC client works the same way: TLS to the bouncer, SASL PLAIN (or server password) with
`<user>/<network>@<client>`. Clients that negotiate `server-time` get the original timestamps; others
see the time prefixed to replayed text as `[HH:mm] `.
