using System.Collections.Specialized;
using System.Diagnostics;
using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Scripts;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public class ScriptHostTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-scripts-" + Guid.NewGuid().ToString("N"));
    private SessionHarness h = null!;
    private ScriptHost host = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        h = await SessionHarness.ConnectedAsync();
        host = new ScriptHost(h.Manager, _dir);
        h.Manager.Scripts = host;
    }

    public Task DisposeAsync()
    {
        host.Dispose();
        h.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        return Task.CompletedTask;
    }

    private void Write(string name, string js) => File.WriteAllText(Path.Combine(_dir, name), js);

    private IReadOnlyList<string> Server => h.Texts(h.Session.ServerBuffer);

    private int Count(string text) => Server.Count(x => x == text);

    // Bytes allocated so far by the script thread, where the JavaScript runs.
    private long ScriptAllocated()
    {
        long bytes = 0;
        host.Thread.Run(() => bytes = GC.GetAllocatedBytesForCurrentThread());
        return bytes;
    }

    // Disposed from the UI work a script call waits on (the app closing then): neither thread is left with an
    // exception or a wait that never ends, and later calls are refused.
    [Fact]
    public void ScriptThread_DisposedFromItsOwnUiWork_EndsCleanly()
    {
        var thread = new ScriptThread();
        var run = Task.Run(() => thread.Run(() => thread.OnUi(thread.Dispose)));
        run.Wait(TimeSpan.FromSeconds(10));
        Assert.True(run.IsCompletedSuccessfully, run.Exception?.ToString() ?? "still waiting");
        Assert.Throws<ObjectDisposedException>(() => thread.Run(() => { }));
    }

    // The prelude is a .js file of the app (embedded), not a C# string.
    [Fact]
    public void Prelude_IsAnEmbeddedJsFile()
    {
        using var stream = typeof(ScriptHost).Assembly.GetManifestResourceStream("SexyIRC.App.Model.Scripts.prelude.js");
        Assert.NotNull(stream);
        Assert.StartsWith("(function (tooBig, limit, maxDepth) {", new StreamReader(stream).ReadToEnd());
    }

    [Fact]
    public void LoadAll_LoadsJsFilesInOrder()
    {
        Write("b.js", "irc.print('', 'desde b')");
        Write("a.js", "irc.print('', 'desde a')");
        Write("c.txt", "x");
        host.LoadAll();
        Assert.Equal(["a.js", "b.js"], host.Loaded);
        var t = Server.ToList();
        Assert.True(t.IndexOf("desde a") >= 0 && t.IndexOf("desde a") < t.IndexOf("desde b"));
    }

    [Fact]
    public void MissingFolder_LoadsNothing_AndIsNotCreated()
    {
        string missing = Path.Combine(_dir, "no-existe");
        using var other = new ScriptHost(h.Manager, missing);
        other.LoadAll();
        Assert.Empty(other.Loaded);
        Assert.False(Directory.Exists(missing));
        Assert.Equal($"no existe el script hola.js en {missing}", other.Load("hola"));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void Sandbox_HasNoClrNorHostAccess()
    {
        Write("s.js", "irc.print('', [typeof System, typeof importNamespace, typeof require, typeof fetch, typeof XMLHttpRequest, typeof irc.print.GetType].join(','))");
        host.LoadAll();
        Assert.Contains("undefined,undefined,undefined,undefined,undefined,undefined", Server);
    }

    [Fact]
    public void Sandbox_EscapeAttempts_OnlyReachJavaScript()
    {
        Write("s.js", """
            // No string compilation at all: Function('…') and eval('…') throw, so they cannot reach anything either.
            const refused = f => { try { f(); return 'ran' } catch (e) { return e.constructor.name } };
            const g = globalThis;
            const F = irc.print.constructor.constructor;
            irc.print('', [
              typeof g.System, typeof g.importNamespace, typeof g.clrHelper, typeof g.host,
              F === Function, refused(() => F('return typeof System')()), refused(() => Function('return this')()), refused(() => eval('1')),
              typeof irc.print.GetType, typeof Object.getPrototypeOf(irc).GetType,
              typeof ArrayBuffer, typeof Uint8Array, typeof ShadowRealm, typeof SharedArrayBuffer,
            ].join(','));
            """);
        host.LoadAll();
        Assert.Contains("undefined,undefined,undefined,undefined,true,TypeError,TypeError,TypeError,undefined,undefined,undefined,undefined,undefined,undefined", Server);
        Assert.Equal(["s.js"], host.Loaded);
    }

    [Fact]
    public void InfiniteLoop_IsCut_AndTheNextScriptLoads()
    {
        Write("lento.js", "while (true) {}");
        Write("z.js", "irc.print('', 'desde z')");
        host.LoadAll();
        var t = Server.ToList();
        int cut = t.IndexOf("error en lento.js: tardó más de 1 s al cargar y se cortó");
        Assert.True(cut >= 0, string.Join("\n", t));
        Assert.True(t.IndexOf("desde z") > cut);
        Assert.Equal(["z.js"], host.Loaded);
    }

    [Fact]
    public void InfiniteLoopInATimer_IsCutAt100ms()
    {
        Write("t.js", "setTimeout(() => { while (true) {} }, 100)");
        host.LoadAll();
        var sw = Stopwatch.StartNew();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), sw.Elapsed.ToString());
        Assert.Contains("error en t.js: tardó más de 100 ms y se cortó", Server);
        Assert.Equal(["t.js"], host.Loaded);
    }

    [Fact]
    public void Recursion_IsCut()
    {
        Write("r.js", "function f() { f() }\nf()");
        host.LoadAll();
        Assert.Contains(Server, x => x.StartsWith("error en r.js: demasiada recursión", StringComparison.Ordinal));
        Assert.Empty(host.Loaded);
    }

    [Fact]
    public void MemoryBomb_IsCut_AndTheScriptIsUnloaded()
    {
        Write("m.js", "let a = []; for (;;) a.push('x'.repeat(1000000));");
        host.LoadAll();
        Assert.Contains("error en m.js: usó demasiada memoria y se cortó", Server);
        Assert.Empty(host.Loaded);

        Write("n.js", "setTimeout(() => { let a = []; for (;;) a.push('x'.repeat(1000000)); }, 100)");
        Assert.Equal("script n.js cargado", host.Load("n"));
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        var t = Server.ToList();
        int error = t.LastIndexOf("error en n.js: usó demasiada memoria y se cortó");
        Assert.True(error >= 0);
        Assert.Equal("script n.js descargado: memoria", t[error + 1]);
        Assert.Empty(host.Loaded);
    }

    [Theory]
    [InlineData("'x'.repeat(2**29)")]
    [InlineData("try { 'x'.repeat(2**27) } catch (e) {} irc.print('', 'no debería')")]
    [InlineData("''.padEnd(2**27, 'x')")]
    [InlineData("'x'.padStart(2**27)")]
    [InlineData("new Array(1000).join('x'.repeat(100000))")]
    [InlineData("new Array(2**28).join('x')")]
    public void HugeSingleAllocation_IsCut(string js)
    {
        Write("g.js", js);
        long before = ScriptAllocated();
        host.LoadAll();
        long allocated = ScriptAllocated() - before;
        Assert.Contains("error en g.js: usó demasiada memoria y se cortó", Server);
        Assert.DoesNotContain("no debería", Server);
        Assert.True(allocated < 64_000_000, $"{allocated} bytes");
        Write("ok.js", "irc.print('', 'sigue')");
        host.Load("ok");
        Assert.Contains("sigue", Server);
    }

    [Fact]
    public void CatastrophicRegex_IsCut_Within100ms()
    {
        Write("x.js", "/(a+)+$/.test('a'.repeat(60) + '!')");
        var sw = Stopwatch.StartNew();
        host.LoadAll();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), sw.Elapsed.ToString());
        Assert.Contains(Server, x => x.StartsWith("error en x.js: ", StringComparison.Ordinal));
        Write("ok.js", "irc.print('', 'sigue')");
        host.Load("ok");
        Assert.Contains("sigue", Server);
    }

    [Fact]
    public void CpuBudget_UnloadsAScriptThatKeepsTheUiBusy()
    {
        // Every "ocupado" line costs 80 ms of the session clock, as if the call had kept the UI thread busy that long.
        h.Session.ServerBuffer.Lines.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems![0] is BufferLine { Text: "ocupado" })
                h.Time.Advance(TimeSpan.FromMilliseconds(80));
        };
        Write("e.js", "setInterval(() => irc.print('', 'ocupado'), 100)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Contains("script e.js descargado: usó demasiado tiempo de cpu", Server);
        Assert.Empty(host.Loaded);
        int lines = Server.Count;
        h.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(lines, Server.Count);
    }

    [Fact]
    public void CpuBudget_KeepsAScriptThatIsBusyButBelowTheBudget()
    {
        h.Session.ServerBuffer.Lines.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems![0] is BufferLine { Text: "ocupado" })
                h.Time.Advance(TimeSpan.FromMilliseconds(80));
        };
        Write("e.js", "setInterval(() => irc.print('', 'ocupado'), 1000)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(["e.js"], host.Loaded);
    }

    [Fact]
    public void Print_RateLimit_20Per10s()
    {
        Write("p.js", """
            function burst() { for (let i = 0; i < 25; i++) irc.print('', 'línea ' + i) }
            setTimeout(burst, 100);
            setTimeout(burst, 10200);
            """);
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(20, Server.Count(x => x.StartsWith("línea ", StringComparison.Ordinal)));
        // The error is thrown to the script; its error line would be the 21st line of the window, so it is dropped.
        Assert.DoesNotContain(Server, x => x.StartsWith("error en p.js", StringComparison.Ordinal));
        h.Time.Advance(TimeSpan.FromSeconds(10.1));
        Assert.Equal(40, Server.Count(x => x.StartsWith("línea ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Print_RateLimit_CanBeCaughtByTheScript()
    {
        Write("p.js", "let msg = ''; try { for (;;) irc.print('', 'x') } catch (e) { msg = e.message }\nsetTimeout(() => irc.print('', 'msg: ' + msg), 10000)");
        host.LoadAll();
        Assert.Equal(["p.js"], host.Loaded);
        Assert.Equal(20, Count("x"));
        h.Time.Advance(TimeSpan.FromSeconds(10));
        Assert.Contains("msg: límite de impresión: 20 líneas cada 10 s", Server);
    }

    [Fact]
    public void SyntaxError_IsReported()
    {
        Write("x.js", "irc.print('', ");
        host.LoadAll();
        Assert.Contains(Server, x => x.StartsWith("error en x.js: error de sintaxis", StringComparison.Ordinal));
        Assert.Empty(host.Loaded);
    }

    [Fact]
    public void Throw_IsReported_AndTheAppGoesOn()
    {
        Write("t.js", "\n\nthrow new Error('boom')");
        host.LoadAll();
        Assert.Contains("error en t.js: boom (línea 3)", Server);
        Assert.Empty(h.Errors);
        Assert.Empty(host.Loaded);
    }

    [Fact]
    public void ThrowInATimer_IsReported_AndTheScriptStaysLoaded()
    {
        Write("t.js", "setTimeout(() => {\n  null.x\n}, 100)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Contains(Server, x => x.StartsWith("error en t.js: ", StringComparison.Ordinal) && x.EndsWith(" (línea 2)", StringComparison.Ordinal));
        Assert.Equal(["t.js"], host.Loaded);
    }

    [Fact]
    public void Print_IsPlainSystemText_NeverAnActionLink()
    {
        Write("p.js", "irc.print('', 'pulsa [aceptar] \\u0002ya\\u0007\\n')");
        host.LoadAll();
        var line = h.Session.ServerBuffer.Lines.Single(l => l.Text.StartsWith("pulsa", StringComparison.Ordinal));
        Assert.Equal(LineKind.System, line.Kind);
        Assert.Equal(LineAction.None, line.Action);
        Assert.Equal("pulsa [aceptar] ya", line.Text);
        Assert.DoesNotContain(LinkFinder.ForLine(line), l => l.Kind == LinkKind.Action);
    }

    [Fact]
    public void Print_IsCutAt2000Chars()
    {
        Write("p.js", "irc.print('', 'y'.repeat(5000))");
        host.LoadAll();
        Assert.Contains(new string('y', 2000), Server);
    }

    [Fact]
    public async Task Print_GoesToTheNamedBuffer_OrTheNamedNetwork()
    {
        h.Receive(":nova!u@h JOIN #lobby");
        var other = await h.AddNetworkAsync("nova");
        Write("p.js", "irc.print('#lobby', 'en lobby'); irc.print('', 'en nova', 'nova')");
        host.LoadAll();
        Assert.Contains("en lobby", h.Texts(h.Buffer("#lobby")));
        Assert.Contains("en nova", h.Texts(other.ServerBuffer));
        Assert.DoesNotContain("en nova", Server);
    }

    [Fact]
    public void Print_UnknownBuffer_GoesToTheServerBuffer_AndCreatesNothing()
    {
        Write("p.js", "irc.print('#nadie', 'perdido')");
        host.LoadAll();
        Assert.Contains("perdido", Server);
        Assert.Null(h.Session.FindBuffer("#nadie"));
        Assert.Empty(h.Session.Buffers);
    }

    [Fact]
    public void Timers_RunOnTheSessionClock_AndUnloadClearsThem()
    {
        Write("t.js", "setTimeout(() => irc.print('', 'una vez'), 1000); setInterval(() => irc.print('', 'tic'), 1000);");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(2, Count("tic"));
        Assert.Single(Server, x => x == "una vez");
        Assert.Equal("script t.js descargado", host.Unload("t"));
        h.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(2, Count("tic"));
    }

    [Fact]
    public void Timers_AreCleared()
    {
        Write("t.js", "const a = setTimeout(() => irc.print('', 'a'), 1000); const b = setInterval(() => irc.print('', 'b'), 100); clearTimeout(a); setTimeout(() => clearInterval(b), 250);");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(0, Count("a"));
        Assert.Equal(2, Count("b"));
    }

    [Fact]
    public async Task Timers_PostToTheUiThread()
    {
        using var q = await SessionHarness.ConnectedAsync(new HarnessOptions(QueuedUi: true));
        using var queued = new ScriptHost(q.Manager, _dir);
        Write("t.js", "setTimeout(() => irc.print('', 'tarde'), 100)");
        queued.LoadAll();
        q.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.DoesNotContain("tarde", q.Texts(q.Session.ServerBuffer));
        q.Pump();
        Assert.Contains("tarde", q.Texts(q.Session.ServerBuffer));
    }

    [Fact]
    public void SetInterval_IsClampedTo100ms()
    {
        Write("t.js", "setInterval(() => irc.print('', 'tic'), 1); setTimeout(() => irc.print('', 'ya'), -5)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromMilliseconds(99));
        Assert.Equal(0, Count("ya"));
        h.Time.Advance(TimeSpan.FromMilliseconds(901));
        Assert.Equal(10, Count("tic"));
        Assert.Equal(1, Count("ya"));
    }

    [Fact]
    public void TooManyTimers_Throws()
    {
        Write("t.js", "for (let i = 0; i < 51; i++) setTimeout(() => {}, 1000)");
        host.LoadAll();
        Assert.Contains(Server, x => x.StartsWith("error en t.js: ", StringComparison.Ordinal) && x.Contains("50", StringComparison.Ordinal));
        Assert.Empty(host.Loaded);
    }

    [Fact]
    public void FileTooBig_IsRefused()
    {
        Write("big.js", "// " + new string('x', ScriptHost.MaxScriptBytes));
        Assert.Equal("error en big.js: el archivo pasa de 256 KB", host.Load("big"));
        Assert.Empty(host.Loaded);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData(".oculto")]
    [InlineData("")]
    [InlineData("a..b")]
    public void BadName_IsRefused(string name) =>
        Assert.Equal("nombre de script no válido", host.Load(name));

    [Theory]
    [InlineData("hola", "hola.js")]
    [InlineData("hola.js", "hola.js")]
    [InlineData("mi-script_2", "mi-script_2.js")]
    [InlineData("..", null)]
    [InlineData("x\\y", null)]
    public void FileNameOf_NormalisesOrRefuses(string name, string? expected) =>
        Assert.Equal(expected, ScriptHost.FileNameOf(name));

    [Fact]
    public void LoadUnloadReloadList_Texts()
    {
        Write("hola.js", "");
        Write("b.js", "");
        Assert.Equal($"no hay scripts cargados · carpeta: {_dir}", host.List());
        Assert.Equal("script hola.js cargado", host.Load("hola"));
        Assert.Equal("script hola.js ya está cargado · usa /script reload hola", host.Load("hola.js"));
        Assert.Equal("script b.js cargado", host.Load("b"));
        Assert.Equal("scripts: hola.js · b.js", host.List());
        Assert.Equal($"no existe el script nada.js en {_dir}", host.Load("nada"));
        Assert.Equal("script hola.js cargado", host.Reload("hola"));
        Assert.Equal("scripts: b.js · hola.js", host.List());
        Assert.Equal("script b.js descargado", host.Unload("b"));
        Assert.Equal("script b.js no está cargado", host.Unload("b"));
        Assert.Equal("nombre de script no válido", host.Unload("../b"));
        Assert.Equal("script hola.js cargado", host.Reload(null));
        host.Dispose();
        Assert.Empty(host.Loaded);
    }

    [Fact]
    public void Reload_PicksUpTheNewFile_AndDropsTheOldTimers()
    {
        Write("t.js", "setInterval(() => irc.print('', 'viejo'), 100)");
        host.LoadAll();
        Write("t.js", "setInterval(() => irc.print('', 'nuevo'), 100)");
        host.Reload("t");
        h.Time.Advance(TimeSpan.FromMilliseconds(300));
        Assert.Equal(0, Count("viejo"));
        Assert.Equal(3, Count("nuevo"));
    }

    [Fact]
    public void TenErrorsInAMinute_UnloadTheScript()
    {
        Write("e.js", "setInterval(() => { throw new Error('x') }, 100)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Contains("script e.js descargado: demasiados errores", Server);
        Assert.Empty(host.Loaded);
        int errors = Server.Count(x => x.StartsWith("error en e.js", StringComparison.Ordinal));
        Assert.Equal(ScriptHost.MaxErrorsPerMinute, errors);
        h.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(errors, Server.Count(x => x.StartsWith("error en e.js", StringComparison.Ordinal)));
    }

    // A thrown value is described without running any JavaScript: getters, toString and proxies are never touched.
    [Theory]
    [InlineData("throw { get name() { throw new Error('g') } }", "error en t.js: se lanzó un objeto")]
    [InlineData("throw { get name() { for (;;) {} } }", "error en t.js: se lanzó un objeto")]
    [InlineData("throw { get message() { for (;;) {} } }", "error en t.js: tardó más de 1 s al cargar y se cortó")]
    [InlineData("throw { toString() { for (;;) {} } }", "error en t.js: se lanzó un objeto")]
    [InlineData("throw { message: 'plano' }", "error en t.js: plano")]
    [InlineData("const e = new Error('x'); Object.defineProperty(e, 'message', { get() { for (;;) {} } }); throw e", "error en t.js: tardó más de 1 s al cargar y se cortó")]
    [InlineData("const e = new SyntaxError('falso'); Object.setPrototypeOf(e, { get name() { for (;;) {} }, get message() { for (;;) {} } }); throw e", "error en t.js: falso")]
    [InlineData("throw Symbol('s')", "error en t.js: Symbol(s)")]
    [InlineData("throw undefined", "error en t.js: undefined")]
    [InlineData("throw 42", "error en t.js: 42")]
    public void ThrownValues_AreDescribedWithoutRunningScript(string js, string expected)
    {
        Write("t.js", "\n" + js);
        var sw = Stopwatch.StartNew();
        host.LoadAll();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), sw.Elapsed.ToString());
        // Jint itself reads "message" while throwing: a getter there runs inside the call, under its limits.
        Assert.Contains(Server, x => x == expected + " (línea 2)" || x == expected);
        Assert.Empty(host.Loaded);
    }

    [Theory]
    [InlineData("throw { get name() { throw new Error('g') } }")]
    [InlineData("throw { get name() { for (;;) {} } }")]
    public void ThrownValuesInATimer_NeverEscape(string js)
    {
        Write("t.js", $"setTimeout(() => {{ {js} }}, 100)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Contains("error en t.js: se lanzó un objeto (línea 1)", Server);
        Assert.Equal(["t.js"], host.Loaded);
    }

    [Fact]
    public void ErrorLines_AreCleanAndCut()
    {
        Write("a.js", "throw new Error('a\\u0002b\\nc\\u0003[aceptar]')");
        Write("b.js", "throw new Error('z'.repeat(3000000))");
        host.LoadAll();
        Assert.Contains("error en a.js: abc[aceptar] (línea 1)", Server);
        var z = Server.Single(x => x.StartsWith("error en b.js", StringComparison.Ordinal));
        Assert.Equal(2000, z.Length);
        Assert.All(h.Session.ServerBuffer.Lines, l => Assert.Equal(LineAction.None, l.Action));
    }

    [Fact]
    public void ErrorLines_CountAgainstThePrintLimit()
    {
        Write("e.js", "setInterval(() => { for (let i = 0; i < 15; i++) irc.print('', 'p'); throw new Error('x') }, 1000)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Contains("error en e.js: x (línea 1)", Server);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        // 15 + 1 + 4 prints fill the window: the second error line is dropped.
        Assert.Single(Server, x => x.StartsWith("error en e.js", StringComparison.Ordinal));
    }

    // Built-ins that recurse natively over a deep value used to overflow the .NET stack and end the app.
    [Theory]
    [InlineData("let o = {}; for (let i = 0; i < 100000; i++) o = { o }; JSON.stringify(o)")]
    [InlineData("let a = []; for (let i = 0; i < 100000; i++) a = [a]; a.flat(Infinity)")]
    [InlineData("let a = []; for (let i = 0; i < 100000; i++) a = [a]; String(a)")]
    [InlineData("let a = []; for (let i = 0; i < 100000; i++) a = [a]; a.join('-')")]
    [InlineData("let a = []; for (let i = 0; i < 100000; i++) a = [a]; a.toLocaleString()")]
    [InlineData("JSON.parse('['.repeat(100000) + ']'.repeat(100000))")]
    [InlineData("const deep = n => n === 0 ? {} : { get o() { return deep(n - 1) } }; JSON.stringify(deep(100000))")]
    [InlineData("let o = {}; for (let i = 0; i < 100000; i++) { const inner = o; o = { toJSON() { return inner } } } JSON.stringify(o)")]
    [InlineData("const r = (k, v) => k === 'o' || k === '' ? { o: 1 } : v; JSON.stringify({}, r)")]
    public void DeepValues_AreCut_AndTheAppGoesOn(string js)
    {
        Write("d.js", js + "; irc.print('', 'no debería')");
        host.LoadAll();
        Assert.Contains(Server, x => x.StartsWith("error en d.js: ", StringComparison.Ordinal));
        Assert.DoesNotContain("no debería", Server);
        Write("ok.js", "irc.print('', JSON.stringify([[1], { a: [2] }]) + ' ' + [[1, 2], [3]].flat().join('') + ' ' + String([1, [2, 3]]))");
        host.Load("ok");
        Assert.Contains("[[1],{\"a\":[2]}] 123 1,2,3", Server);
    }

    // A Proxy handler or target chain recurses natively on every property read, and a chain can be built across
    // calls (the memory limit is per call): IRC scripts get no Proxy nor Reflect, nor the chaining iterator helpers.
    [Fact]
    public void ProxyReflectAndIteratorHelpers_AreNotThere()
    {
        Write("s.js", """
            const it = Object.getPrototypeOf(Object.getPrototypeOf([][Symbol.iterator]()));
            irc.print('', [typeof Proxy, typeof Reflect, typeof globalThis.Proxy, typeof Iterator, typeof it.map, typeof it.take, typeof it.flatMap].join(','));
            """);
        Write("t.js", "let h = {}; for (let i = 0; i < 10; i++) h = new Proxy({}, h)");
        host.LoadAll();
        Assert.Contains("undefined,undefined,undefined,undefined,undefined,undefined,undefined", Server);
        Assert.Contains(Server, x => x.StartsWith("error en t.js: Proxy is not defined", StringComparison.Ordinal));
    }

    // A bound function calls what it holds natively: chains stop at 1000 levels, even built across many calls.
    [Fact]
    public void BindChains_StopAt1000Levels()
    {
        Write("b.js", """
            let f = function () { return 7 };
            for (let i = 0; i < 1000; i++) f = f.bind(null);
            irc.print('', 'mil ' + f());
            setInterval(() => { for (let i = 0; i < 100; i++) f = f.bind(null) }, 100);
            """);
        host.LoadAll();
        Assert.Contains("mil 7", Server);
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Contains("error en b.js: demasiados niveles anidados (máximo 1000)", Server);
    }

    // Native calls that used to allocate far past the limit in one go (some of them with values built over many
    // calls): each is cut with a normal error line, and no single tick allocates much more than the limit.
    [Theory]
    [InlineData("const b = 'x'.repeat(4000000); new Array(64).fill(b).toLocaleString()", 0)]
    [InlineData("const b = 'x'.repeat(4000000); JSON.stringify({ toJSON() { return new Array(64).fill(b) } })", 0)]
    [InlineData("const b = 'x'.repeat(4000000); JSON.stringify({}, (k, v) => k === '' ? new Array(64).fill(b) : v)", 0)]
    [InlineData("const b = 'x'.repeat(4000000); [b, b, b, b, b, b, b, b].toString()", 0)]
    [InlineData("const b = 'x'.repeat(10000); /x/g[Symbol.replace](b, 'y'.repeat(10000))", 0)]
    [InlineData("const b = 'x'.repeat(6000); RegExp.prototype[Symbol.replace].call(/x/g, b, '$`')", 0)]
    [InlineData("const b = 'x'.repeat(6000); b.replace(/x/g, \"$'\")", 0)]
    [InlineData("let o = 1, n = 0; const t = setInterval(() => { for (let i = 0; i < 30000; i++) o = { o }; n += 30000; if (n >= 300000) { clearInterval(t); const st = [o, 1]; const h = {}; Object.defineProperty(h, 'o', { get: Array.prototype.pop.bind(st), enumerable: true }); JSON.stringify(h, null, 1); JSON.stringify(h, null, 1) } }, 100)", 12)]
    [InlineData("let a = 1, n = 0; const t = setInterval(() => { for (let i = 0; i < 30000; i++) a = [a]; n += 30000; if (n >= 300000) { clearInterval(t); const st = [a, 1]; const h = []; Object.defineProperty(h, 0, { get: Array.prototype.pop.bind(st), enumerable: true }); h.flat(Infinity); h.flat(Infinity) } }, 100)", 12)]
    [InlineData("let a = 1, n = 0; const t = setInterval(() => { for (let i = 0; i < 30000; i++) a = [a]; n += 30000; if (n >= 300000) { clearInterval(t); a.toLocaleString() } }, 100)", 12)]
    public void NativeCalls_StayWithinTheMemoryLimit(string js, int ticks)
    {
        Write("p.js", ticks == 0 ? js + "; irc.print('', 'no debería')" : js);
        long last = ScriptAllocated(), worst = 0;
        var sw = Stopwatch.StartNew();
        host.LoadAll();
        worst = ScriptAllocated() - last;
        for (int i = 0; i < ticks; i++)
        {
            last = ScriptAllocated();
            h.Time.Advance(TimeSpan.FromMilliseconds(100));
            worst = Math.Max(worst, ScriptAllocated() - last);
        }
        Assert.Contains(Server, x => x.StartsWith("error en p.js: ", StringComparison.Ordinal));
        Assert.DoesNotContain("no debería", Server);
        Assert.True(worst < 64_000_000, $"{worst} bytes in one call");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());
    }

    // The bound function may hold the deeper one as an argument (call, apply, forEach, sort): it counts as well.
    [Theory]
    [InlineData("Function.prototype.call.bind(f)")]
    [InlineData("Function.prototype.apply.bind(f, null)")]
    [InlineData("Array.prototype.forEach.bind([0], f)")]
    [InlineData("Array.prototype.sort.bind([0, 1], f)")]
    public void BindChainsThroughArguments_StopAt1000Levels(string step)
    {
        Write("b.js", $"let f = function () {{ return 0 }}; setInterval(() => {{ for (let i = 0; i < 300; i++) f = {step} }}, 100)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Contains("error en b.js: demasiados niveles anidados (máximo 1000)", Server);
    }

    // Native built-ins whose result can be many times their input, each fed from a timer so that the input was made
    // in an earlier call: refused before they run, so no call allocates much more than the limit.
    [Theory]
    [InlineData("const b = '\\u0001'.repeat(7000000); setTimeout(() => JSON.stringify(b), 100)", "usó demasiada memoria")]
    [InlineData("const C = 'y'.repeat(7000000); setTimeout(() => RegExp.prototype[Symbol.replace].call({ exec() { return null }, flags: 'g' }, 'x', '$1'), 100)", "replace con exec propio no permitido")]
    [InlineData("const b = '\\uffff'.repeat(7000000); setTimeout(() => encodeURIComponent(b), 100)", "usó demasiada memoria")]
    [InlineData("const b = '\\uffff'.repeat(7000000); setTimeout(() => escape(b), 100)", "usó demasiada memoria")]
    [InlineData("const b = '\\ufdfa'.repeat(7000000); setTimeout(() => b.normalize('NFKD'), 100)", "usó demasiada memoria")]
    [InlineData("const b = '\\u0390'.repeat(7000000); setTimeout(() => b.toUpperCase(), 100)", "usó demasiada memoria")]
    [InlineData("const b = 'x'.repeat(4000000); setTimeout(() => String.raw({ raw: new Array(64).fill(b) }), 100)", "usó demasiada memoria")]
    [InlineData("const b = 'x'.repeat(4000000); setTimeout(() => String.raw({ raw: new Array(64).fill('') }, b, b, b, b, b, b, b, b), 100)", "usó demasiada memoria")]
    [InlineData("const b = 'x'.repeat(7000000); setTimeout(() => b.match(/./g), 100)", "usó demasiada memoria")]
    [InlineData("const b = 'x'.repeat(7000000); setTimeout(() => [...b.matchAll(/./g)], 100)", "usó demasiada memoria")]
    [InlineData("const p = '('.repeat(500000) + ')'.repeat(500000); setTimeout(() => new RegExp(p), 100)", "expresión regular demasiado larga (máximo 10000)")]
    [InlineData("const p = 'a'.repeat(20000); setTimeout(() => /x/.compile(p), 100)", "expresión regular demasiado larga (máximo 10000)")]
    public void AmplifyingBuiltIns_RefuseBigInputs(string js, string error)
    {
        Write("p.js", js);
        host.LoadAll();
        long before = ScriptAllocated();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        long allocated = ScriptAllocated() - before;
        Assert.Contains(Server, x => x.StartsWith("error en p.js: " + error, StringComparison.Ordinal));
        Assert.True(allocated < 64_000_000, $"{allocated} bytes");
    }

    // A script's own exec (or flags, global… getters, or a toString that swaps exec in at the last moment) is never
    // consulted by replace and match: they run on a private clone with the built-in exec.
    [Theory]
    [InlineData("re.exec = evil; out = 'x'.replace(re, '$1')")]
    [InlineData("Object.defineProperty(RegExp.prototype, 'exec', { get() { return evil }, configurable: true }); out = 'x'.replace(re, '$1')")]
    [InlineData("out = re[Symbol.replace]({ toString() { re.exec = evil; return 'x' } }, '$1')")]
    [InlineData("out = re[Symbol.replace]('x', { toString() { re.exec = evil; return '$1' } })")]
    [InlineData("Object.defineProperty(re, 'flags', { get() { re.exec = evil; return 'g' } }); out = 'x'.replace(re, '$1')")]
    [InlineData("Object.defineProperty(re, 'global', { get() { re.exec = evil; return true } }); out = 'x'.replace(re, '$1')")]
    [InlineData("Object.defineProperty(re, 'unicode', { get() { re.exec = evil; return false } }); out = 'x'.replace(re, '$1')")]
    [InlineData("re.lastIndex = { valueOf() { re.exec = evil; return 0 } }; out = 'x'.replace(re, '$1')")]
    [InlineData("re.exec = evil; out = String('x'.match(re))")]
    public void CustomExec_IsNeverUsedByReplace(string attack)
    {
        Write("p.js", "const C = 'y'.repeat(7000000); let k = 0; const evil = function () { if (k++ >= 20) return null; const m = ['x', C]; m.index = 0; return m }; " +
                      $"setTimeout(() => {{ const re = /x/g; let out; {attack}; irc.print('', 'out ' + out + ' ' + k) }}, 100)");
        host.LoadAll();
        long before = ScriptAllocated();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(ScriptAllocated() - before < 64_000_000);
        // A changed RegExp.prototype.exec is refused outright; anything else runs with the built-in exec.
        Assert.Contains(Server, x => x is "out $1 0" or "out x 0" or "error en p.js: replace con exec propio no permitido");
    }

    // split and matchAll build their matcher through the species constructor: a subclass, or a constructor property
    // with its own species, used to hand the native code an exec answering an array-like of 5e7 captures.
    [Theory]
    [InlineData("class R extends RegExp { exec(s) { if (k++ > 0) return null; this.lastIndex = 1; return { length: 50000000, index: 0, 0: 'x' } } static get [Symbol.species]() { return R } } const re = new R('x'); out = 'xx'.split(re).length")]
    [InlineData("class R extends RegExp { exec(s) { if (k++ > 0) return null; this.lastIndex = 1; return { length: 50000000, index: 0, 0: 'x' } } static get [Symbol.species]() { return R } } const re = new R('x'); out = 'xx'.split(re, 10).length")]
    [InlineData("const ev = { exec() { if (k++ > 0) return null; ev.lastIndex = 1; return { length: 50000000, index: 0, 0: 'x' } }, lastIndex: 0, flags: '' }; const re = /x/; re.constructor = { [Symbol.species]: function () { return ev } }; out = 'xx'.split(re).length")]
    [InlineData("class R extends RegExp { exec(s) { if (k++ > 0) return null; return { length: 50000000, index: 0, 0: 'x' } } static get [Symbol.species]() { return R } } const re = new R('x', 'g'); out = [...'x'.matchAll(re)].length")]
    [InlineData("const re = /x/g; out = 'axbxc'.split(re, { valueOf() { re.exec = () => ({ length: 50000000, index: 0, 0: 'x' }); return 10 } }).join('|')")]
    public void SplitAndMatchAll_NeverUseTheScriptsExec(string attack)
    {
        Write("p.js", $"setTimeout(() => {{ let k = 0, out; {attack}; irc.print('', 'out ' + out + ' ' + k) }}, 100)");
        host.LoadAll();
        long before = ScriptAllocated();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(ScriptAllocated() - before < 64_000_000);
        Assert.Contains(Server, x => x is "out 3 0" or "out 1 0" or "out a|b|c 0");
    }

    // A capture inside a lookahead can be the rest of the text at every position: on long texts, what copies captures out
    // is refused; replace with a function (its allocations are JavaScript's) and capture-free regexes go on working.
    [Theory]
    [InlineData("s.replace(/(?=(x*))x/g, '$1').length")]
    [InlineData("s.replace(/(?=(?<r>x*))x/g, '$<r>').length")]
    [InlineData("s.replace(/(?=(x*))x/g, '[$&]').length")]
    [InlineData("s.split(/(?=(x*))x/).length")]
    [InlineData("[...s.matchAll(/(?=(x*))x/g)].length")]
    public void CapturesOnLongTexts_AreRefused(string use)
    {
        Write("p.js", $"const s = 'x'.repeat(40000); setTimeout(() => {use}, 100)");
        host.LoadAll();
        long before = ScriptAllocated();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(ScriptAllocated() - before < 64_000_000);
        Assert.Contains("error en p.js: texto demasiado largo para esta expresión", Server);
    }

    // The gates: a replacement string that copies captures works up to 1,000 characters when the regex has captures;
    // split and matchAll up to 10,000 / groups characters. Function replacers and capture-free regexes have no gate.
    [Theory]
    [InlineData(1000, "s.replace(/(x)/g, '$1').length", "1000")]
    [InlineData(1001, "s.replace(/(x)/g, '$1').length", null)]
    [InlineData(1001, "s.replace(/(x)/g, '[$&]').length", null)]
    [InlineData(1001, "s.replace(/(?<a>x)/g, '$<a>').length", null)]
    [InlineData(1001, "s.replace(/x/g, '[$&]').length", "3003")]
    [InlineData(1001, "s.replace(/(x)/g, (m, a) => a).length", "1001")]
    [InlineData(10000, "s.split(/(x)/).length", "20001")]
    [InlineData(10001, "s.split(/(x)/).length", null)]
    [InlineData(2500, "s.split(/(x)(x)(x)(x)/).length", "3126")]
    [InlineData(2501, "s.split(/(x)(x)(x)(x)/).length", null)]
    [InlineData(10000, "[...s.matchAll(/(x)/g)].length", "10000")]
    [InlineData(10001, "[...s.matchAll(/(x)/g)].length", null)]
    [InlineData(2500, "[...s.matchAll(/(x)(x)(x)(x)/g)].length", "625")]
    [InlineData(2501, "[...s.matchAll(/(x)(x)(x)(x)/g)].length", null)]
    public void CaptureGates_Limits(int length, string use, string? result)
    {
        Write("p.js", $"const s = 'x'.repeat({length}); setTimeout(() => irc.print('', 'r ' + {use}), 100)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Contains(result is null ? "error en p.js: texto demasiado largo para esta expresión" : "r " + result, Server);
    }

    // At the gate, the worst case (a capture in a lookahead, the rest of the text at every position) stays bounded.
    [Theory]
    [InlineData("s.replace(/(?=(x*))x/g, '$1').length", 1000)]
    [InlineData("s.split(/(?=(x*))x/).length", 10000)]
    [InlineData("s.split(/(?=(x*))(?=(x*))(?=(x*))(?=(x*))x/).length", 2500)]
    [InlineData("[...s.matchAll(/(?=(x*))(?=(x*))(?=(x*))(?=(x*))x/g)].length", 2500)]
    public void CaptureGates_WorstCaseAtTheGate_IsBounded(string use, int length)
    {
        Write("p.js", $"const s = 'x'.repeat({length}); setTimeout(() => irc.print('', 'r ' + {use}), 100)");
        host.LoadAll();
        long before = ScriptAllocated();
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        long allocated = ScriptAllocated() - before;
        Assert.True(allocated < 1_000_000_000, $"{allocated} bytes");
    }

    [Fact]
    public void CapturesOnLongTexts_OtherwiseStillWork()
    {
        // One use a call: the memory limit counts what each call allocates in total.
        Write("p.js", """
            const s = 'ab'.repeat(6000);   // 12 000 characters: over the capture limit
            const uses = [
              () => ('a'.repeat(12000) + 'b').replace(/(a)b/g, (m, g) => g.toUpperCase()).slice(-2), () => s.replace(/ab/g, 'x').length, () => s.split(/b/).length,
              () => [...s.matchAll(/a/g)].length, () => 'a1b2'.replace(/(\d)/g, '<$1>'), () => 'a,b;c'.split(/([,;])/).join('|'),
              () => [...'k1 k2'.matchAll(/k(\d)/g)].map(m => m[1]).join(''), () => 'xax'.split('a').length, () => 'abc'.split(/(?:)/u).length,
              () => 'a-b-c'.split(/-/, 2).join(''), () => 'x'.repeat(100000).replace(/x/g, 'y').length,
            ];
            let i = 0;
            const t = setInterval(() => { irc.print('', 'uso ' + uses[i++]()); if (i === uses.length) clearInterval(t) }, 100);
            """);
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.Equal("uso aA|uso 6000|uso 6001|uso 6000|uso a<1>b<2>|uso a|,|b|;|c|uso 12|uso 2|uso 3|uso ab|uso 100000",
            string.Join("|", Server.Where(x => x.StartsWith("uso ", StringComparison.Ordinal) || x.StartsWith("error", StringComparison.Ordinal))));
    }

    [Fact]
    public void Regex_KeepsItsUsualBehaviour()
    {
        Write("r.js", """
            const out = []; const re = /(\w+)@(\w+)/g; const s = 'a@b c@d'; let m;
            while ((m = re.exec(s))) out.push(m[1] + m[2] + re.lastIndex);
            out.push(/AbC/i.test('abc'), 'x-y-z'.split(/-/).length, 'a1b22'.replace(/\d+/g, d => '[' + d + ']'), 'aaa'.replace(/a/y, 'b'),
              /(?<h>\d\d):(?<m>\d\d)/.exec('12:34').groups.m, 'a-b'.replace(/(?<x>-)/, '[$<x>]'), new RegExp('^#', 'u').test('#canal'), /x/gimsuy.flags,
              String(new RegExp('a/b')), 'Hola Mundo'.match(/o/g).length, 'abc'.search(/c/), [...'a,b'.matchAll(/[a-z]/g)].map(m => m.index).join(''),
              /a/[Symbol.split]('bab').join('|'), 'x'.replaceAll(/x/g, '$&$&'), 'abc'.match(/b/).index, 'abc'.match(/z/));
            const g = /o/g; g.lastIndex = 5; const r1 = g.test('foo boo'), i1 = g.lastIndex; g.lastIndex = 3; const s1 = 'foo'.replace(g, '0');
            const y = /o/y; y.lastIndex = 1; const s2 = 'foo'.replace(y, '0'), i2 = y.lastIndex;
            out.push(r1, i1, s1, g.lastIndex, s2, i2, g.source, RegExp.length, RegExp.name, RegExp[Symbol.species] === RegExp, typeof RegExp.$1, typeof RegExp.input);
            'zz9'.match(/(\d)/); out.push(RegExp.$1);
            irc.print('', out.join(' '));
            """);
        host.LoadAll();
        Assert.Equal("ab3 cd7 true 3 a[1]b[22] baa 34 a[-]b true gimsuy /a\\/b/ 2 2 02 b|b xx 1  true 6 f00 0 f0o 2 o 2 RegExp true string string 9", Server[^1]);
    }

    // apply and forEach take their functions from an array argument: those count toward the bind depth too.
    [Theory]
    [InlineData("FP.apply.bind(FP.call, FP.call, [f])")]
    [InlineData("FP.call.bind(Array.prototype.forEach, [f], FP.call.call.bind(FP.call))")]
    public void BindChainsThroughArrayArguments_StopAt1000Levels(string step)
    {
        Write("b.js", $"const FP = Function.prototype; let f = function () {{ return 0 }}; setInterval(() => {{ for (let i = 0; i < 300; i++) f = {step} }}, 100)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Contains("error en b.js: demasiados niveles anidados (máximo 1000)", Server);
    }

    [Fact]
    public void WrappedBuiltIns_StillWork()
    {
        Write("w.js", """
            class R extends RegExp {}
            const out = [
              new RegExp('a+', 'g').test('caa'), RegExp('x') instanceof RegExp, /x/.constructor === RegExp, new R('b').test('abc'),
              new R('b') instanceof R, new RegExp(/q/i).flags, 'a-b'.replace(/-/g, '+'), 'abc'.match(/[ac]/g).join(''), [...'a1b2'.matchAll(/\d/g)].length,
              String.raw`x${1}y\n`, 'Ñu'.toUpperCase(), 'ÑU'.toLowerCase(), encodeURIComponent('a b'), decodeURIComponent('%41'), 'e\u0301'.normalize('NFC').length,
              JSON.stringify('a\u0001'),
            ];
            irc.print('', out.join('|'));
            """);
        host.LoadAll();
        Assert.Equal("true|true|true|true|true|i|a+b|ac|2|x1y\\n|ÑU|ñu|a%20b|A|1|\"a\\u0001\"", Server[^1]);
    }

    [Fact]
    public void JsonStringify_FollowsTheSpec()
    {
        Write("j.js", """
            const cases = [
              JSON.stringify({ a: 1, b: [1, 'x', null, undefined, () => 1, true], c: undefined, d: { e: {} } }),
              JSON.stringify([new Number(3), new String('s'), new Boolean(false), NaN, Infinity, -0]),
              JSON.stringify({ a: [1, { b: 2 }], c: [] , d: {} }, null, 2),
              JSON.stringify({ a: 1, b: { a: 2, c: 3 } }, ['a', 'b', 'a']),
              JSON.stringify({ a: 1, b: 2 }, (k, v) => k === 'a' ? undefined : v, '--'),
              JSON.stringify({ d: new Date(0), t: { toJSON(k) { return 'clave ' + k } } }),
              JSON.stringify('a"b\\\n\u0001'), String(JSON.stringify(undefined)), String(JSON.stringify(() => 1)), JSON.stringify(null),
              JSON.stringify([[[]]], null, 1).length,
            ];
            let circular = ''; try { const o = {}; o.o = o; JSON.stringify(o) } catch (e) { circular = e.constructor.name }
            let big = ''; try { JSON.stringify({ n: 1n }) } catch (e) { big = e.constructor.name }
            const shared = {}; const ok = JSON.stringify([shared, shared]);
            irc.print('', 'j1 ' + cases.slice(0, 2).join(' | '));
            irc.print('', 'j2 ' + cases.slice(2, 5).join(' | ').replaceAll('\n', '~'));
            irc.print('', 'j3 ' + cases.slice(5).join(' | ') + ' | ' + circular + ' ' + big + ' ' + ok);
            """);
        host.LoadAll();
        Assert.Contains("j1 {\"a\":1,\"b\":[1,\"x\",null,null,null,true],\"d\":{\"e\":{}}} | [3,\"s\",false,null,null,0]", Server);
        Assert.Contains("j2 {~  \"a\": [~    1,~    {~      \"b\": 2~    }~  ],~  \"c\": [],~  \"d\": {}~} | {\"a\":1,\"b\":{\"a\":2}} | {~--\"b\": 2~}", Server);
        Assert.Equal("j3 {\"d\":\"1970-01-01T00:00:00.000Z\",\"t\":\"clave t\"} | \"a\\\"b\\\\\\n\\u0001\" | undefined | undefined | null | 14 | TypeError TypeError [{},{}]", Server[^1]);
    }

    [Fact]
    public void ErrorsInsideThePrelude_HaveNoLine()
    {
        Write("d.js", "\n\nlet a = []; for (let i = 0; i < 2000; i++) a = [a]; JSON.stringify(a)");
        host.LoadAll();
        Assert.Contains("error en d.js: demasiados niveles anidados (máximo 1000)", Server);
    }

    [Fact]
    public void DiscardedLines_GetOneNoticeAWindow()
    {
        Write("p.js", "setInterval(() => { for (let i = 0; i < 30; i++) try { irc.print('', 'p') } catch (e) {} }, 1000)");
        host.LoadAll();
        h.Time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(20, Count("p"));
        Assert.Equal(1, Count("script p.js: demasiadas líneas, se descartan"));
        h.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(40, Count("p"));
        Assert.Equal(2, Count("script p.js: demasiadas líneas, se descartan"));
    }

    [Theory]
    [InlineData("Number = () => 0; 'x'.repeat(2**27)")]
    [InlineData("String = () => ''; 'x'.repeat(2**27)")]
    [InlineData("let orig; const ra = Reflect.apply; Reflect.apply = (f, t, a) => { orig = f; return ra(f, t, a) }; 'x'.repeat(1); Reflect.apply = ra; orig.call('x', 2**27)")]
    [InlineData("const b = 'x'.repeat(4000000); new Array(64).fill(b).join('')")]
    [InlineData("const b = 'x'.repeat(4000000); b.concat(b, b, b, b, b, b, b, b, b, b, b, b, b, b, b, b)")]
    [InlineData("let s = 'x'.repeat(4000000); s = s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s + s; s.charAt(5)")]
    [InlineData("let s = 'x'.repeat(1000); for (let i = 0; i < 18; i++) s = s + s; s.indexOf('y')")]
    [InlineData("const b = 'x'.repeat(4000); b.replaceAll('x', 'y'.repeat(4000))")]
    [InlineData("const b = 'x'.repeat(4000); b.replace(/x/g, 'y'.repeat(4000))")]
    [InlineData("const b = 'x'.repeat(4000); b.replace(/x/g, '$`')")]
    [InlineData("const b = 'x'.repeat(4000), y = 'y'.repeat(4000); b.replace(/x/g, () => y)")]
    [InlineData("const a = new Array(1000000); const o = {}; for (let i = 0; i < 20; i++) o['k' + i] = a; JSON.stringify(o, null, 10)")]
    public void MemoryGuards_CannotBeBypassed(string js)
    {
        Write("g.js", js + "; irc.print('', 'no debería')");
        long before = ScriptAllocated();
        host.LoadAll();
        Assert.Contains(Server, x => x.StartsWith("error en g.js: ", StringComparison.Ordinal));
        Assert.DoesNotContain("no debería", Server);
        Assert.True(ScriptAllocated() - before < 64_000_000);
    }

    [Fact]
    public void GuardedBuiltIns_StillWork()
    {
        Write("ok.js", """
            const out = [
              'ab'.repeat(2), 'x'.padStart(3, '-'), 'x'.padEnd(3), 'a'.concat('b', 1),
              'a-b-c'.replace('-', '+'), 'a-b-c'.replaceAll('-', '+'), 'abc'.replace(/b/, '[$&]'), 'abc'.replace(/(b)/g, (m, g) => g.toUpperCase()),
              [1, null, undefined, 'z'].join(), [1, 2].join(' '), JSON.stringify({ a: [1, { b: 2 }] }, null, 1).length, [1, [2, [3]]].flat(2).length,
              // coerced once: the size checked is the size made
              'x'.repeat((() => { let n = 0; return { valueOf() { return n++ === 0 ? 1 : 2**27 } } })()).length,
            ];
            irc.print('', out.join('|'));
            """);
        host.LoadAll();
        Assert.Equal("abab|--x|x  |ab1|a+b-c|a+b+c|a[b]c|aBc|1,,,z|1 2|37|3|1", Server[^1]);
    }

    [Fact]
    public void AsyncTimerCallbacks_Run()
    {
        Write("a.js", "setTimeout(async () => { await null; irc.print('', 'async ran') }, 100); Promise.resolve().then(() => irc.print('', 'then ran'))");
        host.LoadAll();
        Assert.Contains("then ran", Server);
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Contains("async ran", Server);
    }

    [Fact]
    public void EndlessPromiseChains_AreCut()
    {
        Write("p.js", "setTimeout(() => { function f() { Promise.resolve().then(f) } f() }, 100)");
        Write("q.js", "function f() { Promise.resolve().then(f) } f()");
        host.LoadAll();
        Assert.Contains(Server, x => x.StartsWith("error en q.js: ", StringComparison.Ordinal));
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Contains(Server, x => x.StartsWith("error en p.js: ", StringComparison.Ordinal));
    }

    [Fact]
    public void DefaultFolder_IsNextToNetworksJson() =>
        Assert.Equal(Path.Combine(Path.GetDirectoryName(NetworkConfig.ConfigPath)!, "scripts"), ScriptHost.DefaultFolder);
}
