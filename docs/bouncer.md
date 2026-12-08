# sexyirc-bouncer

`sexyirc-bouncer` is a small IRC bouncer (BNC). It stays connected to your networks around the
clock, keeps the history while your clients are away, and replays what you missed, with the original
time, the next time a client connects. It is a single self-contained executable for Linux and macOS
(no .NET install needed), and it is the same binary that SexyIRC uses for its "local bouncer" mode.

## Getting the binary

Download `sexyirc-bouncer-<rid>.tar.gz` from the [Releases](https://github.com/eddyv73/sexyirc/releases)
page (`linux-arm64`, `linux-x64`, `osx-arm64`, `osx-x64`), or build it:

```bash
tools/publish.sh
```

This produces `binario/bouncer/<rid>/sexyirc-bouncer` for `linux-arm64` (Raspberry Pi OS 64-bit),
`linux-x64`, `osx-arm64` (Apple Silicon) and `osx-x64` (Intel Mac). The SexyIRC app builds in `binario/`
carry the matching `sexyirc-bouncer` next to the app executable (`Contents/MacOS/` inside the `.app`), and
`binario/release/` holds the archives uploaded to a GitHub release.

To build just one bouncer by hand:

```bash
dotnet publish src/SexyIRC.Bouncer -c Release -r linux-arm64 -o binario/bouncer/linux-arm64
```

## Installing on a Raspberry Pi (or any Linux box)

```bash
# from your machine
scp binario/bouncer/linux-arm64/sexyirc-bouncer pi@raspberrypi.local:/tmp/

# on the Pi
sudo install -m 755 /tmp/sexyirc-bouncer /usr/local/bin/sexyirc-bouncer
mkdir -p ~/.config/sexyirc-bouncer
sexyirc-bouncer hash-password        # type the password your clients will use; prints its hash
```

`hash-password` reads the password without echo when run in a terminal, or from standard input when
piped (`printf '%s\n' "$PASS" | sexyirc-bouncer hash-password`). Only the hash goes into the config.

### Configuration

Default path: `~/.config/sexyirc-bouncer/bouncer.json` (or `--config <path>`). Keep it private —
it holds the networks' SASL passwords in clear text:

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

| Field | Meaning |
|-------|---------|
| `listen.address` / `listen.port` | Where clients connect (TLS). `0.0.0.0` = every IPv4 interface, `::` = IPv4 + IPv6, `127.0.0.1` = this machine only. |
| `user` / `passwordHash` | Credentials clients log in with. |
| `retentionDays` | History older than this is deleted (checked at start and every hour). Default 30. |
| `newClientBacklog` | Lines per conversation replayed to a client that has never connected before. Default 200. |
| `networks[]` | One upstream connection each. `allowInvalidCertificate` accepts a self-signed network certificate; `sasl` is optional; `channels` are joined on connect. |

Channels you join or part from a client are remembered in `state.json` and survive restarts; the
effective list is the config's `channels` plus joined minus parted. Config changes apply on restart.

Files next to the config: `bouncer.pfx` (the listener's self-signed certificate, created on first run),
`state.json`, `history/` (one plain-text file per network/conversation/day) and `bouncer.pid` while running.

### Running it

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

Write the fingerprint down: clients use it to verify they are talking to your bouncer.
`SIGTERM` or Ctrl+C shut it down cleanly: state is saved, each network gets
`QUIT :sexyirc-bouncer shutting down`, the pid file is removed, exit code 0.
A configuration error prints a message to stderr and exits with code 2.

### Start on boot: systemd (Linux)

`/etc/systemd/system/sexyirc-bouncer.service` (replace `pi` with your user):

```ini
[Unit]
Description=sexyirc-bouncer IRC bouncer
Wants=network-online.target
After=network-online.target

[Service]
User=pi
ExecStart=/usr/local/bin/sexyirc-bouncer run --config /home/pi/.config/sexyirc-bouncer/bouncer.json
Restart=always
RestartSec=5
# Exit code 2 = bad configuration: restarting will not help until the file is fixed.
RestartPreventExitStatus=2

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now sexyirc-bouncer
journalctl -u sexyirc-bouncer -f      # log, including the fingerprint
```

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
launchctl bootout gui/$(id -u)/dev.sexyirc.bouncer     # stop (sends SIGTERM)
```

A binary copied to another Mac from the internet may be quarantined by Gatekeeper:
`xattr -d com.apple.quarantine /usr/local/bin/sexyirc-bouncer`.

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
it matches the `Fingerprint:` line in the bouncer's log. From then on SexyIRC accepts only that
certificate (the dialog shows the pinned fingerprint). Missed messages appear with their original time
in a "mientras no estabas" ("while you were away") block; `[marcar leído]` ("mark as read") folds it.

The **[bouncer local]** ("local bouncer") tab (macOS and Linux) needs none of this: SexyIRC runs the `sexyirc-bouncer` that
ships next to it, with its own config in `~/.config/sexyirc-bouncer-local/`, listening on `127.0.0.1`. It
keeps the networks connected after you close the app, but not while the computer sleeps.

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
