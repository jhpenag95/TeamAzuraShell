using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>Una IA vista en este equipo hoy, con su uso y su consumo.</summary>
public sealed class AiInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Kind { get; init; } // App, Terminal, Editor, Local, Web
    public string? ExePath { get; set; }
    public double SecondsToday { get; set; }
    public double CpuPct { get; set; }
    public long RamBytes { get; set; }
    public int Processes { get; set; }
    public bool InFront { get; set; }
    public DateTime LastSeen { get; set; }
    public long TokIn { get; set; }
    public long TokOut { get; set; }
    public long TokCache { get; set; }
    public long TokTotal => TokIn + TokOut + TokCache;
    public bool Active => Processes > 0 || InFront || (DateTime.Now - LastSeen).TotalMinutes < 10;

    public AiInfo Copy() => (AiInfo)MemberwiseClone();
}

/// <summary>
/// Detecta las IA que se usan en el equipo (apps, asistentes de terminal y de editor, modelos locales y webs en el navegador)
/// y mide, sin internet, su uso de hoy (tiempo en primer plano), su consumo de procesador y memoria y, para
/// Claude Code, los tokens de sus registros locales. Trabaja en un hilo de baja prioridad cada 2 s.
/// </summary>
public static class AiUsage
{
    sealed record Def(string Id, string Name, string Kind, string[] Procs, Func<string, bool>? PathOk, string[] Web);

    static bool IsClaudeCode(string p) => p.Contains(@"\.local\bin\", StringComparison.OrdinalIgnoreCase) ||
                                          p.Contains("claude-code", StringComparison.OrdinalIgnoreCase);

    static readonly Def[] Defs =
    {
        new("claude-code", "Claude Code", "Terminal", new[] { "claude" }, IsClaudeCode, Array.Empty<string>()),
        new("claude", "Claude", "App", new[] { "claude" }, p => !IsClaudeCode(p), new[] { "Claude" }),
        new("chatgpt", "ChatGPT", "App", new[] { "chatgpt" }, null, new[] { "ChatGPT" }),
        new("copilot", "Copilot", "App", new[] { "copilot", "m365copilot" }, null, new[] { "Microsoft Copilot", "Copilot" }),
        new("gh-copilot", "GitHub Copilot", "Editor", new[] { "copilot-runtime", "copilot-language-server" }, null, Array.Empty<string>()),
        new("gemini", "Gemini", "Web", Array.Empty<string>(), null, new[] { "Gemini" }),
        new("perplexity", "Perplexity", "App", new[] { "perplexity" }, null, new[] { "Perplexity" }),
        new("deepseek", "DeepSeek", "Web", Array.Empty<string>(), null, new[] { "DeepSeek" }),
        new("grok", "Grok", "Web", Array.Empty<string>(), null, new[] { "Grok" }),
        new("mistral", "Le Chat", "Web", Array.Empty<string>(), null, new[] { "Le Chat" }),
        new("codex", "Codex", "Terminal", new[] { "codex" }, null, Array.Empty<string>()),
        new("cursor", "Cursor", "Editor", new[] { "cursor" }, null, Array.Empty<string>()),
        new("ollama", "Ollama", "Local", new[] { "ollama", "ollama app", "ollama_llama_server" }, null, Array.Empty<string>()),
        new("lmstudio", "LM Studio", "Local", new[] { "lm studio" }, null, Array.Empty<string>()),
    };

    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    { "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc", "zen", "librewolf", "waterfox" };

    static readonly Dictionary<string, Regex> WebRx = Defs.SelectMany(d => d.Web).Distinct()
        .ToDictionary(w => w, w => new Regex(@"(^|[\s\-|·—:(])" + Regex.Escape(w) + @"($|[\s\-|·—:)])", RegexOptions.Compiled));

    static readonly object Gate = new();
    static readonly Dictionary<string, AiInfo> State = Defs.ToDictionary(d => d.Id, d => new AiInfo { Id = d.Id, Name = d.Name, Kind = d.Kind });
    static readonly Dictionary<int, (string? Path, DateTime Start)> PathCache = new();
    static readonly Dictionary<int, TimeSpan> CpuPrev = new();
    static DateTime _cpuAt, _lastTick = DateTime.Now, _lastSave = DateTime.Now, _lastLogs = DateTime.MinValue, _lastProcs = DateTime.MinValue;
    static DateOnly _day = DateOnly.FromDateTime(DateTime.Now);
    static Thread? _thread;
    static volatile bool _run;
    static Dispatcher? _ui;

    /// <summary>Se dispara en el hilo de la interfaz cuando cambian los datos.</summary>
    public static event Action? Changed;

    public static long TotalRam { get; } = Math.Max(1, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    static string StorePath => Path.Combine(Settings.Dir, "ia_uso.json");

    public static void Start(Dispatcher ui)
    {
        if (_run) return;
        _ui = ui;
        Load();
        _run = true;
        _thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Azura IA" };
        _thread.Start();
    }

    public static void Stop()
    {
        _run = false;
        Save();
    }

    /// <summary>Copia de las IA usadas hoy o activas, la más usada primero.</summary>
    public static List<AiInfo> Snapshot()
    {
        lock (Gate)
            return State.Values.Where(a => a.Active || a.SecondsToday >= 30 || a.TokTotal > 0)
                .OrderByDescending(a => a.InFront).ThenByDescending(a => a.Processes > 0)
                .ThenByDescending(a => a.SecondsToday).Select(a => a.Copy()).ToList();
    }

    static void Loop()
    {
        while (_run)
        {
            try { Tick(); } catch (Exception ex) { Log.Error("ia", ex); }
            Thread.Sleep(2000);
        }
    }

    static void Tick()
    {
        var now = DateTime.Now;
        double dt = Math.Min(5, (now - _lastTick).TotalSeconds);
        _lastTick = now;
        lock (Gate)
        {
            if (DateOnly.FromDateTime(now) != _day) // nuevo día: se empieza de cero
            {
                _day = DateOnly.FromDateTime(now);
                foreach (var a in State.Values) { a.SecondsToday = 0; a.TokIn = a.TokOut = a.TokCache = 0; }
                _seen.Clear(); _stamps.Clear();
            }
        }
        // 1) ¿qué IA está en primer plano? (cada 2 s)
        string? front = FrontAi();
        lock (Gate)
            foreach (var a in State.Values)
            {
                a.InFront = a.Id == front;
                if (a.InFront) { a.SecondsToday += dt; a.LastSeen = now; }
            }
        // 2) procesos, procesador y memoria (cada 4 s)
        if ((now - _lastProcs).TotalSeconds >= 4) { _lastProcs = now; Processes(now); }
        // 3) registros de Claude Code (cada 30 s)
        if ((now - _lastLogs).TotalSeconds >= 30) { _lastLogs = now; ClaudeLogs(); }
        if ((now - _lastSave).TotalSeconds >= 60) { _lastSave = now; Save(); }
        // límites del plan de Claude (cada 3 min) mientras se usa Claude o Claude Code
        bool claude;
        lock (Gate) claude = State["claude-code"].Active || State["claude"].Active;
        if (claude && _ui != null) ClaudeLimits.Refresh(_ui, () => Changed?.Invoke());
        _ui?.BeginInvoke(() => Changed?.Invoke());
    }

    static string? PathOf(int pid, Process? p = null)
    {
        DateTime start = default;
        try { start = (p ?? Process.GetProcessById(pid)).StartTime; } catch { }
        if (PathCache.TryGetValue(pid, out var c) && c.Start == start) return c.Path;
        var path = Native.ProcessPath((uint)pid);
        PathCache[pid] = (path, start);
        return path;
    }

    static Def? Match(string name, string? path)
    {
        foreach (var d in Defs)
            if (d.Procs.Contains(name, StringComparer.OrdinalIgnoreCase) && (d.PathOk == null || (path != null && d.PathOk(path))))
                return d;
        return null;
    }

    static string? FrontAi()
    {
        var h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var path = PathOf((int)pid);
        if (path == null) return null;
        var name = Path.GetFileNameWithoutExtension(path);
        if (Match(name, path) is { } d) return d.Id;
        if (!Browsers.Contains(name)) return null;
        var title = Native.Title(h);
        foreach (var def in Defs)
            foreach (var w in def.Web)
                if (WebRx[w].IsMatch(title)) return def.Id;
        return null;
    }

    static void Processes(DateTime now)
    {
        var totals = Defs.ToDictionary(d => d.Id, _ => (cpu: TimeSpan.Zero, ram: 0L, n: 0, path: (string?)null));
        var alive = new HashSet<int>();
        double span = _cpuAt == default ? 0 : (now - _cpuAt).TotalSeconds;
        var cpuDelta = Defs.ToDictionary(d => d.Id, _ => 0.0);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var name = p.ProcessName;
                if (!Defs.Any(d => d.Procs.Contains(name, StringComparer.OrdinalIgnoreCase))) continue;
                var path = PathOf(p.Id, p);
                if (Match(name, path) is not { } d) continue;
                alive.Add(p.Id);
                try
                {
                    var cpu = p.TotalProcessorTime;
                    if (CpuPrev.TryGetValue(p.Id, out var prev) && span > 0) cpuDelta[d.Id] += (cpu - prev).TotalSeconds;
                    CpuPrev[p.Id] = cpu;
                    var t = totals[d.Id];
                    totals[d.Id] = (t.cpu + cpu, t.ram + p.WorkingSet64, t.n + 1, t.path ?? path);
                }
                catch { var t = totals[d.Id]; totals[d.Id] = (t.cpu, t.ram, t.n + 1, t.path ?? path); }
            }
        }
        foreach (var k in CpuPrev.Keys.Where(k => !alive.Contains(k)).ToList()) CpuPrev.Remove(k);
        foreach (var k in PathCache.Keys.Where(k => !alive.Contains(k)).ToList()) if (PathCache.Count > 400) PathCache.Remove(k);
        _cpuAt = now;
        lock (Gate)
            foreach (var d in Defs)
            {
                var a = State[d.Id];
                var t = totals[d.Id];
                a.Processes = t.n;
                a.RamBytes = t.ram;
                a.CpuPct = span > 0 ? Math.Clamp(cpuDelta[d.Id] / (span * Environment.ProcessorCount) * 100, 0, 100) : a.CpuPct;
                if (t.path != null) a.ExePath ??= t.path;
                if (t.n > 0) a.LastSeen = now;
            }
    }

    // ---------------------------------------------------------------- Claude Code: tokens y tiempo activo de hoy
    static readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> _seen = new();
    static readonly List<DateTime> _stamps = new();
    static readonly Regex StampRx = new("\"timestamp\":\"([^\"]+)\"", RegexOptions.Compiled);

    static void ClaudeLogs()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
        if (!Directory.Exists(root)) return;
        var today = DateTime.Today;
        long tin = 0, tout = 0, tcache = 0;
        bool any = false;
        foreach (var f in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
        {
            FileInfo fi;
            try { fi = new FileInfo(f); } catch { continue; }
            if (fi.LastWriteTime < today) continue;
            _offsets.TryGetValue(f, out long off);
            if (fi.Length < off) off = 0;
            if (fi.Length == off) continue;
            try
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long len = fs.Length;
                var buf = new byte[4 << 20];
                var carry = new List<byte>();
                fs.Seek(off, SeekOrigin.Begin);
                long pos = off;
                // bloques de 4 MB; solo se procesan líneas completas (la última puede estar a medio escribir)
                while (pos < len)
                {
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, len - pos));
                    if (n <= 0) break;
                    int last = Array.LastIndexOf(buf, (byte)'\n', n - 1);
                    if (last < 0) { carry.AddRange(buf.AsSpan(0, n).ToArray()); pos += n; continue; }
                    carry.AddRange(buf.AsSpan(0, last + 1).ToArray());
                    foreach (var lineText in System.Text.Encoding.UTF8.GetString(carry.ToArray()).Split('\n'))
                        if (lineText.Length > 0) Line(lineText, today, ref tin, ref tout, ref tcache, ref any);
                    carry.Clear();
                    carry.AddRange(buf.AsSpan(last + 1, n - last - 1).ToArray());
                    pos += n;
                    off = pos - carry.Count;
                }
                _offsets[f] = off;
            }
            catch { }
        }
        lock (Gate)
        {
            var a = State["claude-code"];
            if (any) { a.TokIn += tin; a.TokOut += tout; a.TokCache += tcache; }
            // tiempo activo: suma de los intervalos entre mensajes separados por menos de 5 minutos
            _stamps.Sort();
            double secs = 0;
            for (int i = 1; i < _stamps.Count; i++)
            {
                var gap = (_stamps[i] - _stamps[i - 1]).TotalSeconds;
                if (gap <= 300) secs += gap;
            }
            if (_stamps.Count > 4000) _stamps.RemoveRange(0, _stamps.Count - 4000);
            a.SecondsToday = Math.Max(a.SecondsToday, secs);
            if (_stamps.Count > 0 && _stamps[^1] > a.LastSeen) a.LastSeen = _stamps[^1];
        }
    }

    static void Line(string lineText, DateTime today, ref long tin, ref long tout, ref long tcache, ref bool any)
    {
        var m = StampRx.Match(lineText);
        if (!m.Success || !DateTimeOffset.TryParse(m.Groups[1].Value, out var ts)) return;
        var local = ts.LocalDateTime;
        if (local < today) return;
        lock (Gate) _stamps.Add(local);
        if (!lineText.Contains("\"usage\"") || !lineText.Contains("\"assistant\"")) return;
        try
        {
            using var doc = JsonDocument.Parse(lineText);
            var r = doc.RootElement;
            var msg = r.GetProperty("message");
            string key = (msg.TryGetProperty("id", out var id) ? id.GetString() : "") + "|" +
                         (r.TryGetProperty("requestId", out var rq) ? rq.GetString() : "");
            lock (Gate) if (!_seen.Add(key)) return;
            var u = msg.GetProperty("usage");
            long G(string n) => u.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
            tin += G("input_tokens") + G("cache_creation_input_tokens");
            tout += G("output_tokens");
            tcache += G("cache_read_input_tokens");
            any = true;
        }
        catch { }
    }

    // ---------------------------------------------------------------- guardar el tiempo de hoy
    sealed class Stored { public string Day { get; set; } = ""; public Dictionary<string, double> Seconds { get; set; } = new(); }

    static void Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var s = JsonSerializer.Deserialize<Stored>(File.ReadAllText(StorePath));
            if (s == null || s.Day != _day.ToString("yyyy-MM-dd")) return;
            lock (Gate)
                foreach (var (id, secs) in s.Seconds)
                    if (State.TryGetValue(id, out var a) && id != "claude-code") a.SecondsToday = secs;
        }
        catch { }
    }

    static void Save()
    {
        try
        {
            Stored s;
            lock (Gate) s = new Stored { Day = _day.ToString("yyyy-MM-dd"), Seconds = State.Values.Where(a => a.SecondsToday > 0).ToDictionary(a => a.Id, a => Math.Round(a.SecondsToday)) };
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(s));
        }
        catch { }
    }

    // ---------------------------------------------------------------- formato
    public static string Time(double secs)
    {
        if (secs < 60) return secs < 1 ? "0 min" : "<1 min";
        var t = TimeSpan.FromSeconds(secs);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{(int)t.TotalMinutes} min";
    }

    public static string Bytes(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : $"{b / (double)(1L << 20):0} MB";

    public static string Tokens(long n) => n >= 1_000_000 ? $"{n / 1e6:0.0#} M" : n >= 1000 ? $"{n / 1e3:0.#} k" : n.ToString();
}
