# Scripts

SexyIRC can run small JavaScript scripts that react to IRC events, send lines and add their own slash
commands. Each script runs in its own sandbox: it has no access to files, the network or processes, and
every call has a time and memory limit. A script that misbehaves is cut off and, if it keeps at it,
unloaded. It never takes the app down.

## Where scripts go

Scripts are `.js` files in the `scripts` folder of the app's data folder, next to `networks.json` (and
the `logs` folder). `/script list` shows the exact path when no script is loaded. The app never creates
the folder, so make it yourself.

When the app starts, every `*.js` file in that folder is loaded in name order, before any network
connects, so scripts also see the first connection. Only failures are shown. A file name must start with
a letter or digit and may use letters, digits, `.`, `_` and `-` (up to 64 characters), and a file may be
at most 256 KB. Symbolic links are refused: a script must be a plain file in the folder. If a script fails
while there is no network yet, its error shows up in the first network you add.

## The `/script` command

| Command | What it does |
| --- | --- |
| `/script list` | lists the loaded scripts (or, if there are none, the folder) |
| `/script load hola` | loads `hola.js` (the `.js` is optional) |
| `/script unload hola` | unloads it: its handlers, commands and timers go away |
| `/script reload hola` | unloads it and loads it again from disk |
| `/script reload` | reloads every loaded script |

`irc.print` shows its line in the buffer you give it. A script's errors, and the notice that it was
unloaded, go to the server buffer of the active network. The app's messages are in Spanish. For example, `error en hola.js: x is not defined
(línea 3)` means "error in hola.js … (line 3)", and `script hola.js descargado: demasiados errores` means
"unloaded: too many errors".

## API

Scripts get one global object, `irc`, plus the timer functions. The optional `network` argument is a
network name as shown in the tree (any case). When you leave it out, the script uses:

- in an event handler, the event's network;
- in a command, the network of the buffer you typed it in;
- anywhere else (top-level code, timers), the active network.

Timers don't remember where they were set, so pass `ctx.network` or `e.network` along if you need it.

| Function | What it does |
| --- | --- |
| `irc.on(event, fn)` | calls `fn(e)` on every `event` (list below); an unknown name throws a `TypeError` |
| `irc.say(target, text[, network])` | sends a message to one channel or nick, the same as `/msg`. A nick's private buffer opens with your line. Several targets (`bob,carol`) are refused |
| `irc.send(line[, network])` | sends a raw IRC line, e.g. `irc.send('MODE #lobby +m')`. Everything from the first line break or NUL on is dropped, so one call is one line |
| `irc.print(buffer, text[, network])` | shows a line in a buffer of that network (`''` or an unknown buffer: the server buffer). It sends nothing |
| `irc.command(name, fn)` | adds `/name`. `fn(args, ctx)` gets the rest of the line as `args` and `ctx = { network, buffer }` (`buffer` is `''` in the server buffer) |
| `setTimeout(fn, ms)`, `setInterval(fn, ms)` | timers, at least 100 ms; they return an id |
| `clearTimeout(id)`, `clearInterval(id)` | stop a timer |

`irc.send` and `irc.say` throw `no conectado` ("not connected") when the network isn't connected. A
message to services (NickServ, ChanServ…) is never written to the local log, whether it is sent with
`irc.say` or `irc.send`.

Command names are lowercase: a letter, then up to 31 letters, digits, `_` or `-`. A script can't take a
name that a built-in command (or alias, such as `/j`) or another script already uses (`/join ya existe`).
Script commands appear on the second line of `/help`, and `/help name` names the script.

## Events

Every event object has `network`, plus:

| Event | Fields |
| --- | --- |
| `message` | `target`, `nick`, `text`, `action` (a `/me`), `private` |
| `notice` | `target`, `nick`, `text` |
| `join` | `channel`, `nick`, `self` |
| `part` | `channel`, `nick`, `reason`, `self` |
| `quit` | `nick`, `reason` |
| `kick` | `channel`, `nick` (who kicks), `kicked`, `reason` |
| `nick` | `nick` (old), `newNick`, `self` |
| `connect` | — |
| `disconnect` | `reason` |

- `target` is the channel. For a private message or notice to you, it is **your own nick**, and `nick`
  is the sender, so to answer a private message use `irc.say(e.nick, …)`.
- `text` has the colour and formatting codes removed. A missing `reason` is `null`.
- `message` and `notice` never fire for your own lines (including what scripts send), for history
  replayed by the server (chathistory, playback) or for lines from ignored users. Replying to a message therefore never loops.
- A DCC chat (the `=nick` buffer) fires no events, and `irc.say('=bob', …)` is refused.
- `join`, `part` and `nick` also fire for you, with `self: true`. `disconnect` fires once for each
  `connect`.
- Events are handled one at a time. An event that happens while a script is running waits until that
  script's call has finished, so a handler never runs inside another one.

## Limits

| Limit | Value | What happens |
| --- | --- | --- |
| Time per call (handler, command, timer) | 100 ms | the call is cut: `tardó más de 100 ms y se cortó` |
| Time to load a file | 1 s | the script isn't loaded |
| CPU time | more than 1 s within any 10 s | the script is unloaded |
| Memory per call | 16 MB | the call is cut and the script is unloaded |
| Recursion | 64 nested calls | `demasiada recursión` |
| Nesting (JSON, `flat`, bound functions) | 1000 levels | a `RangeError` |
| `irc.send` + `irc.say` | 20 lines every 10 s, per script | `límite de envío: 20 líneas cada 10 s` is thrown |
| `irc.print` and error lines | 20 lines every 10 s, per script, together | an `irc.print` over the limit throws `límite de impresión: 20 líneas cada 10 s` (an error like any other); error lines over the limit are dropped, with one notice each 10 s |
| Errors | 10 in a minute | the script is unloaded |
| Timers | 50 at a time, at least 100 ms | an error / shorter delays become 100 ms |
| Handlers and commands | 100 `irc.on` and 50 `irc.command` per script | an error |
| Regular expressions | 100 ms per match | the call is cut |
| Script file | 256 KB | it isn't loaded |

## What scripts can't do

- No files, no network (no `fetch`, sockets or `require`), no processes, no access to .NET.
- No `eval` and no `new Function('…')`: code can't be built from strings.
- No `Proxy` or `Reflect`, no typed arrays (`ArrayBuffer`, `Uint8Array`, `DataView`…), no
  `SharedArrayBuffer`, `Atomics`, `WeakRef`, `FinalizationRegistry`, `ShadowRealm`, `WebAssembly`, and
  no iterator helpers (`iterator.map`, `filter`, `take`…).
- Some built-ins refuse very large inputs so that a single call can't build a huge string:
  - `match`, `matchAll`, `normalize`, `toUpperCase`/`toLowerCase`, `escape` and the URI functions
    refuse texts longer than 1,000,000 characters.
  - `repeat`, `padStart`, `padEnd`, `concat`, `join`, `replace`, `String.raw` and `JSON.stringify`
    refuse results bigger than the memory limit.
  - A regular expression's source may be at most 10,000 characters.
- Capture groups on long texts: a regex that has capture groups can't be used for a replacement string
  that copies captures (`$1`, `$<name>`, `$&`) on a text longer than 1,000 characters, nor for `split`
  or `matchAll` on a text longer than 10,000 characters divided by the number of groups (2,500 with four
  groups). Use a function as the replacer: `s.replace(re, (m, a) => …)` is fine. `` $` `` and
  `$'` can also be refused on long texts, because the result would be too big.

## Known limits of the sandbox

The sandbox is a JavaScript engine (Jint) with limits on top, and a few things can't be fully bounded.
They only matter for a script written to cause trouble. Scripts are files that you install yourself;
nothing from IRC can load one.

- A regular expression built at run time (`new RegExp(text)` or a string pattern) can run for up to
  **5 s** instead of 100 ms before it is cut. The app freezes for that time, once, and then the CPU budget
  unloads the script.
- Some single operations on huge strings that a script has built up over several calls (template
  literals with many big pieces, spreading or listing the keys of a multi-megabyte string, huge
  `BigInt` values) can, once, use up to about **1.6 GB** of memory for a moment and/or freeze the app for
  up to about **16 s**. The call is then cut and the script unloaded. Nothing crashes and nothing gets
  out of the sandbox.
- A call that is cut stops where it was, so a handler can leave its own variables half updated.
- The limits count everything a script does, whoever caused it. A script that answers every message
  can be pushed over its send, print or error limits by someone flooding a channel, and then unloaded.
  Make such scripts answer only to what they need (a `!command`, a nick) and not too often.
- The 100 ms limit is real time: on a very busy machine, a normal call can now and then be cut. The
  error line tells you when that happens.

## Example 1: greet whoever joins #lobby

`hola.js`:

```js
// Says hello to everyone who joins #lobby, except to ourselves.
irc.on('join', e => {
  if (e.self || e.channel.toLowerCase() !== '#lobby') return;
  irc.say(e.channel, `hola, ${e.nick}`);
});
```

When alice joins #lobby, the channel gets `hola, alice`. When you join, nothing is sent.

## Example 2: `/slap` and a reminder

`slap.js`:

```js
// /slap nick: a friendly trout, in the channel or private chat where you type it.
irc.command('slap', (args, ctx) => {
  const nick = args.trim();
  if (nick === '' || ctx.buffer === '') {
    irc.print(ctx.buffer, 'usage: /slap nick (in a channel or private chat)');
    return;
  }
  irc.say(ctx.buffer, `slaps ${nick} around a bit with a large trout`);
});

// /remind minutes text: shows the text in this buffer after that many minutes.
irc.command('remind', (args, ctx) => {
  const [minutes, ...words] = args.split(' ');
  const ms = Number(minutes) * 60 * 1000;
  if (!(ms > 0) || words.length === 0) {
    irc.print(ctx.buffer, 'usage: /remind minutes text');
    return;
  }
  // A timer runs on the active network unless it is told otherwise: keep the command's.
  setTimeout(() => irc.print(ctx.buffer, 'reminder: ' + words.join(' '), ctx.network), ms);
  irc.print(ctx.buffer, `reminder set for ${minutes} min`);
});
```

In #lobby, `/slap bob` sends `slaps bob around a bit with a large trout`, and
`/remind 10 bob owes alice a coffee` shows `reminder: bob owes alice a coffee` in #lobby ten minutes later.
After `/script load slap`, `/help` lists `/remind` and `/slap` on its second line.
