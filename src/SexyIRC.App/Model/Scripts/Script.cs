using System.Diagnostics;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Native.Error;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model.Scripts;

/// <summary>
/// One loaded script file in its own Jint engine. The engine sees nothing of .NET: no CLR interop, only the global
/// <c>irc</c> object and the timer functions, all of them <see cref="ClrFunction"/>s written here. Every call into
/// JavaScript goes through <see cref="Run"/>, which has the time, memory and recursion limits of one call, never lets
/// an exception out and adds the time taken to the script's CPU budget. Called on the UI thread; the JavaScript itself
/// runs on the host's script thread, which has a deep stack, while the UI thread waits.
/// </summary>
internal sealed partial class Script : IDisposable
{
    // Jint checks memory only between statements and some built-ins recurse on the .NET stack, so before user code
    // runs this prelude (source "<sexyirc>"):
    // - removes what IRC scripts do not need and could be abused: the binary buffers (2^28 bytes in one call),
    //   ShadowRealm (a second set of them), the GC callbacks, Proxy and Reflect (a handler chain recurses natively
    //   in every property read), and the iterator helpers (a chain of them recurses natively in next());
    // - limits bind chains (a bound function calls what it holds natively, as target, argument or array argument)
    //   to 1000 levels;
    // - rewrites in JS, iteratively, the built-ins that walk nested values: JSON.stringify, Array flat, join and
    //   toLocaleString; what they build is checked against the memory limit as it grows, and depth is ≤ 1000;
    // - makes the built-ins that turn a small argument into a big string (repeat, padStart/End, concat, replace,
    //   replaceAll, RegExp [Symbol.replace], String.raw) check the size first: a .NET exception through tooBig, which
    //   no script can catch; RegExp replace and match run on a private clone that only knows the built-in exec;
    // - refuses inputs over a million characters to the ones whose result can be several times the input (match,
    //   matchAll, normalize, case mapping, escape, the URI functions), and RegExp sources over 10 000 characters
    //   (the RegExp global becomes a wrapper with the same prototype).
    // Every intrinsic it uses is captured here, so a script that replaces String, Number… changes nothing; values
    // are coerced once and the coerced value is what the original gets.
    // The prelude is Model/Scripts/prelude.js, embedded in the app (one final newline, which the file adds, is dropped).
    private static readonly string Guards = Prelude();

    private static string Prelude()
    {
        using var stream = typeof(Script).Assembly.GetManifestResourceStream("SexyIRC.App.Model.Scripts.prelude.js")
            ?? throw new InvalidOperationException("prelude.js is not embedded");
        using var reader = new StreamReader(stream);
        string text = reader.ReadToEnd();
        return text.EndsWith('\n') ? text[..^1] : text;
    }

    // The prelude's source name: no script file can have it, so its positions are never shown as a line.
    private const string PreludeSource = "<sexyirc>";

    // Deeper values are refused by JSON.parse and the guarded built-ins, which recurse natively.
    private const int MaxDepth = 1000;

    private readonly ScriptHost _host;
    private readonly Engine _engine;
    private ObjectInstance? _syntaxErrorPrototype;   // read before any script code runs
    private readonly CallTimeLimit _callLimit = new();
    private readonly Dictionary<int, (ITimer Timer, JsValue Callback, bool Repeat)> _timers = [];
    private readonly Queue<DateTimeOffset> _prints = new();
    private readonly Queue<DateTimeOffset> _errors = new();
    private readonly Queue<(DateTimeOffset At, TimeSpan Took)> _cpu = new();
    private readonly Queue<DateTimeOffset> _sends = new();
    private readonly Dictionary<string, List<JsValue>> _handlers = [];   // event type → irc.on functions, in order
    private readonly Dictionary<string, JsValue> _commands = [];        // verb → irc.command function
    private NetworkSession? _session;                                    // the network of the event or command being run
    private int _lastTimer;
    private bool _loading;
    private bool _disposed;
    private DateTimeOffset? _discardNotice;            // when "demasiadas líneas" was last shown

    /// <summary>Builds the engine on the host's script thread; throws only on a bug of the prelude.</summary>
    public Script(ScriptHost host, string name)
    {
        _host = host;
        Name = name;
        Engine? engine = null;
        host.Thread.Run(() => engine = Build());
        _engine = engine!;
    }

    /// <summary>The file name, "hola.js".</summary>
    public string Name { get; }

    /// <summary>The verbs it added with irc.command, lowercase.</summary>
    public IReadOnlyCollection<string> Commands => _commands.Keys;

    /// <summary>Runs the file's code (with <see cref="ScriptHost.LoadLimit"/>); null, or the error line when it failed.</summary>
    public string? Load(string code)
    {
        _loading = true;
        _callLimit.Limit = ScriptHost.LoadLimit;
        _host.Enter();
        try
        {
            return Run(() => _engine.Execute(code, Name)).Error;
        }
        finally
        {
            _loading = false;
            _callLimit.Limit = ScriptHost.CallLimit;
            _host.Leave();
        }
    }

    /// <summary>Calls each irc.on handler of <paramref name="e"/>'s type, one call each, with a new event object.</summary>
    public void Deliver(NetworkSession session, ScriptEvent e)
    {
        if (_disposed || !_handlers.TryGetValue(e.Type, out var handlers)) return;
        var fields = e.Fields.Prepend(new("network", session.Entry.Name));
        JsValue? obj = null;
        _host.Thread.Run(() => obj = Object(fields));
        foreach (var handler in handlers.ToList()) Call(session, handler, obj!);
    }

    /// <summary>Runs the irc.command function of <paramref name="verb"/>; false when this script has none.</summary>
    public bool RunCommand(string verb, string args, NetworkSession? session, string buffer)
    {
        if (_disposed || !_commands.TryGetValue(verb, out var fn)) return false;
        JsValue? context = null;
        _host.Thread.Run(() => context = Object([new("network", session?.Entry.Name), new("buffer", buffer)]));
        Call(session, fn, new JsString(args), context!);
        return true;
    }

    // A plain object of strings, bools and nulls; on the script thread.
    private JsObject Object(IEnumerable<KeyValuePair<string, object?>> fields)
    {
        var o = new JsObject(_engine);
        foreach (var (key, value) in fields)
            o.Set(key, value switch
            {
                string text => new JsString(text),
                bool b => b ? JsBoolean.True : JsBoolean.False,
                _ => JsValue.Null,
            });
        return o;
    }

    /// <summary>
    /// Calls <paramref name="callback"/> of a loaded script: an error is shown in the server buffer, and the script is
    /// unloaded when it ran out of memory, failed too often or used too much CPU time.
    /// </summary>
    public void Call(NetworkSession? session, JsValue callback, params JsValue[] args)
    {
        if (_disposed) return;
        var outer = _session;
        _session = session;
        _host.Enter();
        try
        {
            Finish(Run(() => _engine.Invoke(callback, args)));
        }
        finally
        {
            _session = outer;
            _host.Leave();
        }
    }

    private void Finish((string? Error, bool Memory) result)
    {
        var (error, memory) = result;
        if (_disposed) return;
        var now = _host.Time.GetUtcNow();
        if (error is not null)
        {
            Report(error);
            if (memory)
            {
                _host.Drop(this, "memoria");
                return;
            }
            _errors.Enqueue(now);
            while (now - _errors.Peek() >= TimeSpan.FromMinutes(1)) _errors.Dequeue();
            if (_errors.Count >= ScriptHost.MaxErrorsPerMinute)
            {
                _host.Drop(this, "demasiados errores");
                return;
            }
        }
        while (_cpu.Count > 0 && now - _cpu.Peek().At >= ScriptHost.CpuWindow) _cpu.Dequeue();
        if (_cpu.Aggregate(TimeSpan.Zero, (sum, c) => sum + c.Took) > ScriptHost.CpuBudget)
            _host.Drop(this, "usó demasiado tiempo de cpu");
    }

    /// <summary>Stops its timers and frees the engine.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var t in _timers.Values) t.Timer.Dispose();
        _timers.Clear();
        _engine.Dispose();
    }

    private Engine Build()
    {
        var engine = new Engine(o =>
        {
            o.Strict();
            o.Interop.Enabled = false;              // never AllowClr: no namespaces, types or reflection
            o.LimitMemory(ScriptHost.MemoryLimit);
            o.LimitRecursion(ScriptHost.RecursionLimit);
            o.Constraints.StackOverflowGuard = true; // a catchable RangeError when an interpreted call finds the stack nearly gone
            o.Constraints.RegexTimeout = ScriptHost.RegexTimeout;
            o.Constraints.MaxArraySize = (uint)(ScriptHost.MemoryLimit / 16);
            o.MaxJsonParseDepth(MaxDepth);
            o.DisableStringCompilation();           // no eval nor new Function: parsing megabytes of source in one call
                                                    // allocates hundreds of MB outside the memory limit
            o.Constraint(_callLimit);
        });
        _syntaxErrorPrototype = (ObjectInstance)((ObjectInstance)engine.GetValue("SyntaxError")).Get("prototype");
        ClrFunction Native(string name, Func<JsValue, JsValue[], JsValue> body, int length) => new(engine, name, body, length);

        var irc = new JsObject(engine);
        irc.Set("print", Native("print", Print, 2));
        irc.Set("on", Native("on", On, 2));
        irc.Set("send", Native("send", Send, 1));
        irc.Set("say", Native("say", Say, 2));
        irc.Set("command", Native("command", Command, 2));
        engine.SetValue("irc", irc);
        engine.SetValue("setTimeout", Native("setTimeout", (_, a) => SetTimer(a, repeat: false), 2));
        engine.SetValue("setInterval", Native("setInterval", (_, a) => SetTimer(a, repeat: true), 2));
        engine.SetValue("clearTimeout", Native("clearTimeout", ClearTimer, 1));
        engine.SetValue("clearInterval", Native("clearInterval", ClearTimer, 1));

        _callLimit.Limit = ScriptHost.LoadLimit;
        engine.Invoke(engine.Evaluate(Guards, PreludeSource), Native("tooBig", (_, _) => throw new ScriptMemoryException(), 0),
            (double)ScriptHost.MemoryLimit, (double)MaxDepth);
        _callLimit.Limit = ScriptHost.CallLimit;
        return engine;
    }

    // Never throws: the error line ("error en hola.js: …") and whether it ran out of memory. The call, and the promise
    // jobs it left, run on the script thread (deep stack) under the limits of one call.
    private (string? Error, bool Memory) Run(Action call)
    {
        long start = _host.Time.GetTimestamp();
        string? error = null;
        bool memory = false;
        try
        {
            _host.Thread.Run(() =>
            {
                if (_host.DuringCall is { } during) _host.Thread.OnUi(during);
                call();
                _engine.Advanced.ProcessTasks();
            });
        }
        catch (Exception ex)
        {
            memory = ex is MemoryLimitExceededException or ScriptMemoryException;
            error = ScriptHost.Clean($"error en {Name}: {Describe(ex)}");
        }
        _cpu.Enqueue((_host.Time.GetUtcNow(), _host.Time.GetElapsedTime(start)));
        return (error, memory);
    }

    // Runs no JavaScript at all (no getters, no toString, no proxies): only own data properties of real errors and
    // plain objects are read.
    private string Describe(Exception ex)
    {
        try
        {
            return ex switch
            {
                JavaScriptException js => Thrown(js.Error, out bool syntax) is var m && syntax
                    ? "error de sintaxis: " + WithoutPosition(m) + Line(js)
                    : m + Line(js),
                Acornima.ParseErrorException parse => "error de sintaxis: " + WithoutPosition(parse.Description) +
                                                      (parse.LineNumber > 0 ? $" (línea {parse.LineNumber})" : ""),
                RegexMatchTimeoutException => "una expresión regular tardó demasiado y se cortó",   // a TimeoutException too
                TimeoutException when _loading => "tardó más de 1 s al cargar y se cortó",
                TimeoutException => "tardó más de 100 ms y se cortó",
                MemoryLimitExceededException or ScriptMemoryException => "usó demasiada memoria y se cortó",
                RecursionDepthOverflowException or InsufficientExecutionStackException => "demasiada recursión",
                _ => ex.Message,
            };
        }
        catch (Exception)
        {
            return "error desconocido";
        }
    }

    private string Thrown(JsValue value, out bool syntax)
    {
        syntax = false;
        switch (value)
        {
            case ErrorInstance e:
                syntax = ReferenceEquals(e.Prototype, _syntaxErrorPrototype);
                return OwnText(e, "message") is { Length: > 0 } m ? m : "error sin mensaje";
            case JsObject o:
                return OwnText(o, "message") ?? "se lanzó un objeto";
            case ObjectInstance:
                return "se lanzó un objeto";
            default:
                return value.ToString();
        }
    }

    private static string? OwnText(ObjectInstance o, string key) =>
        o.GetOwnProperty(key) is { } d && d.IsDataDescriptor() && d.Value is JsString s ? s.ToString() : null;

    private static string Line(JavaScriptException js) =>
        js.Location.Start.Line > 0 && js.Location.SourceFile != PreludeSource ? $" (línea {js.Location.Start.Line})" : "";

    // "Unexpected end of input (hola.js:1:15)" → "Unexpected end of input": the line is added apart.
    private static string WithoutPosition(string message) => PositionSuffix().Replace(message, "");

    [GeneratedRegex(@"\s*\([^()]*:\d+:\d+\)$")]
    private static partial Regex PositionSuffix();

    // Error lines count against the same limit as irc.print; the extra ones are dropped.
    private void Report(string line)
    {
        if (TakePrint()) _host.Show(line);
    }

    private bool TakePrint()
    {
        var now = _host.Time.GetUtcNow();
        while (_prints.Count > 0 && now - _prints.Peek() >= ScriptHost.SendWindow) _prints.Dequeue();
        if (_prints.Count >= ScriptHost.MaxPrintsPerWindow)
        {
            // One notice a window, outside the limit, so that the user knows lines are being lost.
            if (_discardNotice is not { } last || now - last >= ScriptHost.SendWindow)
            {
                _discardNotice = now;
                _host.Thread.OnUi(() => _host.Show($"script {Name}: demasiadas líneas, se descartan"));
            }
            return false;
        }
        _prints.Enqueue(now);
        return true;
    }

    private JsValue Print(JsValue self, JsValue[] args)
    {
        if (!TakePrint())
            throw new JavaScriptException(_engine.Intrinsics.Error,
                $"límite de impresión: {ScriptHost.MaxPrintsPerWindow} líneas cada {ScriptHost.SendWindow.TotalSeconds:0} s");
        string buffer = Text(args.At(0)), text = ScriptHost.Clean(Text(args.At(1)));
        string? network = Network(args, 2);
        bool printed = false;
        _host.Thread.OnUi(() => printed = _host.Print(buffer, text, _host.SessionFor(_session, network)));
        if (!printed) throw new JavaScriptException(_engine.Intrinsics.Error, $"no hay ninguna red {network}");
        return JsValue.Undefined;
    }

    private JsValue On(JsValue self, JsValue[] args)
    {
        string type = Text(args.At(0));
        if (!ScriptEvent.Types.Contains(type))
            throw new JavaScriptException(_engine.Intrinsics.TypeError, $"evento desconocido: {type}");
        if (args.At(1) is not Function handler)
            throw new JavaScriptException(_engine.Intrinsics.TypeError, "irc.on necesita una función");
        if (_handlers.Values.Sum(h => h.Count) >= ScriptHost.MaxHandlers)
            throw new JavaScriptException(_engine.Intrinsics.Error, $"demasiados manejadores (máximo {ScriptHost.MaxHandlers})");
        if (!_handlers.TryGetValue(type, out var list)) _handlers[type] = list = [];
        list.Add(handler);
        return JsValue.Undefined;
    }

    // irc.send(línea[, red]): a raw line, cut at the first CR, LF or NUL (also before the services check of SendRaw).
    private JsValue Send(JsValue self, JsValue[] args)
    {
        string line = Cut(Text(args.At(0)));
        string? network = Network(args, 1);
        string? error = null;
        _host.Thread.OnUi(() =>
        {
            if (_host.SessionFor(_session, network) is not { } s) error = $"no hay ninguna red {network}";
            else if (s.State != SessionState.Connected) error = "no conectado";
            else if (!TakeSend()) error = SendLimitText;
            else if (line.Length > 0 && !s.SendRaw(line)) error = "no conectado";
        });
        if (error is not null) throw new JavaScriptException(_engine.Intrinsics.Error, error);
        return JsValue.Undefined;
    }

    // irc.say(destino, texto[, red]): one channel or nick, as /msg (a query opens for a nick; services are never logged).
    private JsValue Say(JsValue self, JsValue[] args)
    {
        string target = Text(args.At(0)), text = Cut(Text(args.At(1)));
        string? network = Network(args, 2);
        if (target.Contains(','))
            throw new JavaScriptException(_engine.Intrinsics.Error, "un solo destino por mensaje");
        bool channel = IsChannelName(target);
        // CR, LF, NUL, a space or ':' in the target would add parameters or lines to the PRIVMSG, or name a buffer with them.
        if (!IrcTargets.IsValidTarget(target) || (!channel && (!NotifyTracker.IsValidNick(target) || target[0] == '=')))
            throw new JavaScriptException(_engine.Intrinsics.Error, $"destino no válido: {ScriptHost.Clean(target)}");
        string? error = null;
        _host.Thread.OnUi(() =>
        {
            if (_host.SessionFor(_session, network) is not { } s) error = $"no hay ninguna red {network}";
            else if (s.State != SessionState.Connected) error = "no conectado";
            else if (!TakeSend()) error = SendLimitText;
            else if (text.Length == 0) { }
            else if (channel) s.SendTo(target, text);
            else s.Send(s.OpenQuery(target), text);
        });
        if (error is not null) throw new JavaScriptException(_engine.Intrinsics.Error, error);
        return JsValue.Undefined;
    }

    private JsValue Command(JsValue self, JsValue[] args)
    {
        string name = Text(args.At(0));
        if (!CommandName().IsMatch(name))
            throw new JavaScriptException(_engine.Intrinsics.Error, "nombre de comando no válido");
        if (args.At(1) is not Function fn)
            throw new JavaScriptException(_engine.Intrinsics.TypeError, "irc.command necesita una función");
        bool taken = _commands.ContainsKey(name);
        if (!taken) _host.Thread.OnUi(() => taken = _host.CommandTaken(name));
        if (taken) throw new JavaScriptException(_engine.Intrinsics.Error, $"/{name} ya existe");
        if (_commands.Count >= ScriptHost.MaxCommands)
            throw new JavaScriptException(_engine.Intrinsics.Error, $"demasiados comandos (máximo {ScriptHost.MaxCommands})");
        _commands[name] = fn;
        return JsValue.Undefined;
    }

    private static readonly string SendLimitText =
        $"límite de envío: {ScriptHost.MaxSendsPerWindow} líneas cada {ScriptHost.SendWindow.TotalSeconds:0} s";

    // irc.send and irc.say share one window per script; UI thread.
    private bool TakeSend()
    {
        var now = _host.Time.GetUtcNow();
        while (_sends.Count > 0 && now - _sends.Peek() >= ScriptHost.SendWindow) _sends.Dequeue();
        if (_sends.Count >= ScriptHost.MaxSendsPerWindow) return false;
        _sends.Enqueue(now);
        return true;
    }

    private static string? Network(JsValue[] args, int i) =>
        args.Length > i && !args[i].IsUndefined() && !args[i].IsNull() ? Text(args[i]) : null;

    private static string Cut(string text)
    {
        int cut = text.AsSpan().IndexOfAny('\r', '\n', '\0');
        return cut >= 0 ? text[..cut] : text;
    }

    private static bool IsChannelName(string s) => s.Length > 0 && s[0] is '#' or '&' or '+' or '!';

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,31}$")]
    private static partial Regex CommandName();

    private JsValue SetTimer(JsValue[] args, bool repeat)
    {
        var callback = args.At(0);
        if (callback is not Function)
            throw new JavaScriptException(_engine.Intrinsics.TypeError, (repeat ? "setInterval" : "setTimeout") + " necesita una función");
        if (_timers.Count >= ScriptHost.MaxTimers)
            throw new JavaScriptException(_engine.Intrinsics.Error, $"demasiados temporizadores (máximo {ScriptHost.MaxTimers})");
        double ms = TypeConverter.ToNumber(args.At(1));
        var delay = double.IsNaN(ms) || ms < ScriptHost.MinInterval.TotalMilliseconds
            ? ScriptHost.MinInterval
            : TimeSpan.FromMilliseconds(Math.Min(ms, int.MaxValue));
        int id = ++_lastTimer;
        var timer = _host.Time.CreateTimer(_ => _host.Post(() => Fire(id)), null, delay,
            repeat ? delay : Timeout.InfiniteTimeSpan);
        _timers[id] = (timer, callback, repeat);
        return id;
    }

    private JsValue ClearTimer(JsValue self, JsValue[] args)
    {
        double id = TypeConverter.ToNumber(args.At(0));
        if (id is >= 1 and <= int.MaxValue && _timers.Remove((int)id, out var t)) t.Timer.Dispose();
        return JsValue.Undefined;
    }

    private void Fire(int id)
    {
        if (_disposed || !_timers.TryGetValue(id, out var t)) return;
        if (!t.Repeat)
        {
            _timers.Remove(id);
            t.Timer.Dispose();
        }
        Call(null, t.Callback);
    }

    private static string Text(JsValue v) => v.IsUndefined() || v.IsNull() ? "" : TypeConverter.ToString(v);

    /// <summary>A guarded built-in would make a value bigger than the memory limit (a .NET exception: no script can catch it).</summary>
    private sealed class ScriptMemoryException : Exception;

    /// <summary>
    /// The time limit of one call, which Jint resets at every Execute/Invoke; real time, as it protects the UI thread
    /// (the CPU budget, on the session clock, is apart).
    /// </summary>
    private sealed class CallTimeLimit : Constraint
    {
        private long _start;
        public TimeSpan Limit { get; set; }
        public override void Reset() => _start = Stopwatch.GetTimestamp();

        public override void Check()
        {
            if (Stopwatch.GetElapsedTime(_start) > Limit) throw new TimeoutException();
        }
    }
}
