using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model.Scripts;

/// <summary>Loads the scripts of one folder, each in its own sandboxed Jint engine; UI thread only.</summary>
/// <remarks>
/// Every script line (its errors, what it prints, being unloaded by a limit) goes to the server buffer of the active
/// network. The methods that answer a command return the line to show instead of showing it. An event that arrives
/// while a script is running (a line it sent echoed back, say) is never handled inside that call: it waits in a FIFO
/// queue of the host and is handled when the outermost call returns.
/// </remarks>
public sealed partial class ScriptHost : IDisposable
{
    public static string DefaultFolder => Path.Combine(Path.GetDirectoryName(NetworkConfig.ConfigPath)!, "scripts");
    public static readonly TimeSpan CallLimit = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(1);   // la carga inicial (Execute en frío); CallLimit vale para eventos y temporizadores
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan CpuBudget = TimeSpan.FromSeconds(1);    // tiempo de script acumulado por script…
    public static readonly TimeSpan CpuWindow = TimeSpan.FromSeconds(10);   // …dentro de cualquier ventana de 10 s: al pasarlo se descarga
    public const int MaxPrintsPerWindow = 20;                               // irc.print, por script y SendWindow
    public const long MemoryLimit = 16_000_000;
    public const int RecursionLimit = 64;
    public const int MaxScriptBytes = 256 * 1024;
    public const int MaxSendsPerWindow = 20;                         // irc.send + irc.say, per script
    public static readonly TimeSpan SendWindow = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(100);
    public const int MaxTimers = 50;
    public const int MaxErrorsPerMinute = 10;
    public const int MaxHandlers = 100;                              // irc.on, per script
    public const int MaxCommands = 50;                               // irc.command, per script

    private const int MaxLineLength = 2000;

    private readonly SessionManager _sessions;
    private readonly List<Script> _loaded = [];
    private readonly Queue<(NetworkSession Session, ScriptEvent Event)> _queue = new();
    private int _depth;          // calls into JavaScript in progress
    private bool _draining;
    private readonly List<string> _waiting = [];   // lines shown before there was any network
    private const int MaxWaitingLines = 50;

    public ScriptHost(SessionManager sessions, string folder)
    {
        _sessions = sessions;
        Folder = folder;
        sessions.Sessions.CollectionChanged += OnSessionsChanged;
    }

    public string Folder { get; }

    /// <summary>"hola.js", in load order.</summary>
    public IReadOnlyList<string> Loaded => _loaded.Select(s => s.Name).ToList();

    /// <summary>The verbs the loaded scripts added with irc.command, lowercase, sorted.</summary>
    public IReadOnlyCollection<string> Commands => _loaded.SelectMany(s => s.Commands).Order(StringComparer.Ordinal).ToList();

    /// <summary>Only for tests: run on the UI thread inside every call into JavaScript.</summary>
    internal Action? DuringCall { get; set; }

    internal TimeProvider Time => _sessions.Time;

    internal void Post(Action action) => _sessions.Post(action);

    /// <summary>Where every script's JavaScript runs.</summary>
    internal ScriptThread Thread { get; } = new();

    /// <summary>A script's text as a line: no formatting or control codes, at most 2000 characters.</summary>
    internal static string Clean(string text)
    {
        var clean = new string(IrcFormatting.StripCodes(text).Where(c => !char.IsControl(c)).ToArray());
        return clean.Length > MaxLineLength ? clean[..MaxLineLength] : clean;
    }

    /// <summary>Loads every *.js of the folder, sorted ordinal; only failures are shown. A missing folder loads nothing and is not created.</summary>
    public void LoadAll()
    {
        if (!Directory.Exists(Folder)) return;
        var names = Directory.EnumerateFiles(Folder, "*.js")
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(n => n.EndsWith(".js", StringComparison.Ordinal) && FileNameOf(n) == n)
            .Order(StringComparer.Ordinal)
            .ToList();
        foreach (var name in names)
        {
            var (loaded, line) = TryLoad(name);
            if (!loaded) Show(line);
        }
    }

    /// <summary>Loads one script; the line to show.</summary>
    public string Load(string name) => TryLoad(name).Line;

    /// <summary>Unloads one script (its timers stop); the line to show.</summary>
    public string Unload(string name)
    {
        if (FileNameOf(name) is not { } file) return "nombre de script no válido";
        if (Find(file) is not { } script) return $"script {file} no está cargado";
        _loaded.Remove(script);
        script.Dispose();
        return $"script {file} descargado";
    }

    /// <summary>Unloads and loads again <paramref name="name"/> (or, when null, every loaded script); the line to show.</summary>
    public string Reload(string? name)
    {
        if (name is not null)
        {
            if (FileNameOf(name) is not { } file) return "nombre de script no válido";
            if (Find(file) is not null) Unload(file);
            return Load(file);
        }
        var all = Loaded;
        if (all.Count == 0) return List();
        return string.Join(" · ", all.Select(n => Reload(n)));
    }

    public string List() =>
        _loaded.Count == 0 ? $"no hay scripts cargados · carpeta: {Folder}" : "scripts: " + string.Join(" · ", Loaded);

    /// <summary>"hola" | "hola.js" → "hola.js"; null when it is not ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ or has "..".</summary>
    public static string? FileNameOf(string name)
    {
        if (!ValidName().IsMatch(name) || name.Contains("..", StringComparison.Ordinal)) return null;
        return name.EndsWith(".js", StringComparison.Ordinal) ? name : name + ".js";
    }

    /// <summary>Unloads everything and ends the script thread.</summary>
    public void Dispose()
    {
        foreach (var s in _loaded) s.Dispose();
        _loaded.Clear();
        _queue.Clear();
        _sessions.Sessions.CollectionChanged -= OnSessionsChanged;
        Thread.Dispose();
    }

    /// <summary>
    /// Hands <paramref name="e"/> of <paramref name="session"/> to every loaded script with a handler for it, in load
    /// order; while a call into JavaScript is in progress it is queued instead (FIFO) and handled after that call.
    /// </summary>
    internal void Dispatch(NetworkSession session, ScriptEvent e)
    {
        if (_depth > 0 || _draining)
        {
            _queue.Enqueue((session, e));
            return;
        }
        Deliver(session, e);
    }

    /// <summary>Runs the script command <paramref name="verb"/> typed in <paramref name="active"/>; false when no script has it.</summary>
    internal bool TryRunCommand(string verb, string args, Buffer active)
    {
        if (_loaded.FirstOrDefault(s => s.Commands.Contains(verb)) is not { } script) return false;
        var session = _sessions.Sessions.FirstOrDefault(s => ReferenceEquals(s.ServerBuffer, active) || s.Buffers.Contains(active))
                      ?? ActiveSession();
        return script.RunCommand(verb, args, session, active.Kind == BufferKind.Server ? "" : active.Name);
    }

    /// <summary>The file of the script that added <paramref name="verb"/>, or null.</summary>
    internal string? CommandOwner(string verb) => _loaded.FirstOrDefault(s => s.Commands.Contains(verb))?.Name;

    /// <summary>A built-in command (name or alias) or one of a loaded script.</summary>
    internal bool CommandTaken(string verb) => CommandCatalog.Find(verb) is not null || CommandOwner(verb) is not null;

    /// <summary>Around every call into JavaScript; the queue is handled when the outermost one ends.</summary>
    internal void Enter() => _depth++;

    internal void Leave()
    {
        if (--_depth > 0 || _draining) return;
        _draining = true;
        try
        {
            while (_queue.TryDequeue(out var next))
            {
                try { Deliver(next.Session, next.Event); }
                catch (Exception ex) { _sessions.ReportError("script event", ex); }
            }
        }
        finally
        {
            _draining = false;
        }
    }

    private void Deliver(NetworkSession session, ScriptEvent e)
    {
        Enter();
        try
        {
            foreach (var script in _loaded.ToList())
            {
                if (!_loaded.Contains(script)) continue;
                // Script errors never get here; this is a bug of ours, and the other scripts still get the event.
                try { script.Deliver(session, e); }
                catch (Exception ex) { _sessions.ReportError("script event", ex); }
            }
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>
    /// The network a script means: the one called <paramref name="network"/> (any case) when given, else the one of
    /// the event or command being run, else the active one; null when there is no such network.
    /// </summary>
    internal NetworkSession? SessionFor(NetworkSession? current, string? network) =>
        network is not null
            ? _sessions.Sessions.FirstOrDefault(x => string.Equals(x.Entry.Name, network, StringComparison.OrdinalIgnoreCase))
            : current ?? ActiveSession();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex ValidName();

    private Script? Find(string file) => _loaded.FirstOrDefault(s => s.Name == file);

    private (bool Loaded, string Line) TryLoad(string name)
    {
        if (FileNameOf(name) is not { } file) return (false, "nombre de script no válido");
        if (Find(file) is not null) return (false, $"script {file} ya está cargado · usa /script reload {file[..^3]}");
        string path = Path.Combine(Folder, file);
        string code;
        try
        {
            var info = new FileInfo(path);
            // A link could point anywhere outside the folder: only plain files are scripts.
            if (info.LinkTarget is not null) return (false, $"nombre de script no válido: {file} es un enlace");
            if (!info.Exists) return (false, $"no existe el script {file} en {Folder}");
            if (info.Length > MaxScriptBytes) return (false, $"error en {file}: el archivo pasa de {MaxScriptBytes / 1024} KB");
            code = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"error en {file}: {ex.Message}");
        }

        Script script;
        try
        {
            script = new Script(this, file);
        }
        catch (Exception ex)
        {
            return (false, Clean($"error en {file}: {ex.Message}"));
        }
        if (script.Load(code) is { } error)
        {
            script.Dispose();
            return (false, error);
        }
        _loaded.Add(script);
        return (true, $"script {file} cargado");
    }

    /// <summary>A loaded script went over a limit: it is unloaded and the reason is shown.</summary>
    internal void Drop(Script script, string reason)
    {
        if (!_loaded.Remove(script)) return;
        script.Dispose();
        Show($"script {script.Name} descargado: {reason}");
    }

    /// <summary>
    /// A line in the server buffer of the active network (or of the first one). With no network yet (a script that
    /// failed at start with an empty network list), the line waits for the first network.
    /// </summary>
    internal void Show(string text)
    {
        if (ActiveSession() is not { } s)
        {
            if (_waiting.Count < MaxWaitingLines) _waiting.Add(Clean(text));
            return;
        }
        ShowWaiting(s);
        Add(s.ServerBuffer, Clean(text));
    }

    private void ShowWaiting(NetworkSession s)
    {
        foreach (var line in _waiting) Add(s.ServerBuffer, line);
        _waiting.Clear();
    }

    private void OnSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_waiting.Count > 0 && ActiveSession() is { } s) ShowWaiting(s);
    }

    /// <summary>
    /// irc.print: <paramref name="text"/> (already clean) in <paramref name="buffer"/> of <paramref name="s"/> (see
    /// <see cref="SessionFor"/>); an unknown buffer or "" is the server buffer, and nothing is created. False when
    /// there is no such network.
    /// </summary>
    internal bool Print(string buffer, string text, NetworkSession? s)
    {
        if (s is null) return false;
        Add(buffer.Length == 0 ? s.ServerBuffer : s.FindBuffer(buffer) ?? s.ServerBuffer, text);
        return true;
    }

    private NetworkSession? ActiveSession() =>
        (_sessions.Active is { } a
            ? _sessions.Sessions.FirstOrDefault(s => ReferenceEquals(s.ServerBuffer, a) || s.Buffers.Contains(a))
            : null)
        ?? _sessions.Sessions.FirstOrDefault();

    private void Add(Buffer b, string text) =>
        b.Add(new BufferLine(Time.GetUtcNow(), LineKind.System, "", text, IsSelf: false, IsHistory: false, IsMention: false));
}

/// <summary>
/// The one thread on which the scripts' JavaScript runs, with a 64 MB stack: built-ins that recurse natively on a deep
/// value would end the whole app with a stack overflow on a normal 1 MB thread. <see cref="Run"/> blocks the UI thread
/// until the call is done (bounded by the per-call limits), and the script side gets back to the waiting UI thread with
/// <see cref="OnUi"/>; each side runs the other's requests while it waits, so nesting never deadlocks.
/// </summary>
internal sealed class ScriptThread : IDisposable
{
    private const int StackSize = 64 * 1024 * 1024;

    private readonly BlockingCollection<Action> _toScript = new();
    private readonly BlockingCollection<Action> _toUi = new();
    private Thread? _thread;

    private bool OnScriptThread => ReferenceEquals(System.Threading.Thread.CurrentThread, _thread);

    /// <summary>Runs <paramref name="call"/> on the script thread and waits; its exception is rethrown here.</summary>
    public void Run(Action call)
    {
        if (OnScriptThread)
        {
            call();
            return;
        }
        if (_toScript.IsAddingCompleted) throw new ObjectDisposedException(nameof(ScriptThread));
        _thread ??= StartThread();
        ExceptionDispatchInfo? error = null;
        bool done = false;
        bool queued = TryAdd(_toScript, () =>
        {
            try { call(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            _toUi.Add(() => done = true);
        });
        if (!queued) throw new ObjectDisposedException(nameof(ScriptThread));
        while (!done) _toUi.Take()();
        error?.Throw();
    }

    /// <summary>From the script thread: runs <paramref name="action"/> on the UI thread that is waiting in <see cref="Run"/>.</summary>
    public void OnUi(Action action)
    {
        if (!OnScriptThread)
        {
            action();
            return;
        }
        ExceptionDispatchInfo? error = null;
        bool done = false;
        _toUi.Add(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            // Disposed by the action (the app closing): the script thread no longer takes work, so say it directly.
            if (!TryAdd(_toScript, () => done = true)) Volatile.Write(ref done, true);
        });
        while (!Volatile.Read(ref done))
        {
            try
            {
                _toScript.Take()();
            }
            catch (InvalidOperationException) when (_toScript.IsCompleted)
            {
                SpinWait.SpinUntil(() => Volatile.Read(ref done));   // completed and empty: done is set directly
            }
        }
        error?.Throw();
    }

    public void Dispose() => _toScript.CompleteAdding();

    // TryAdd still throws once adding is completed: false then.
    private static bool TryAdd(BlockingCollection<Action> queue, Action work)
    {
        try { return queue.TryAdd(work); }
        catch (InvalidOperationException) { return false; }
    }

    private Thread StartThread()
    {
        var thread = new Thread(() =>
        {
            foreach (var work in _toScript.GetConsumingEnumerable()) work();
        }, StackSize) { IsBackground = true, Name = "scripts" };
        thread.Start();
        return thread;
    }
}
