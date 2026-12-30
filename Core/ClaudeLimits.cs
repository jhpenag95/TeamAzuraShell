using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>
/// Límites del plan de Claude (los mismos porcentajes de la página de uso de Claude): sesión actual (5 h)
/// y semanal de todos los modelos. Usa la sesión que Claude Code ya tiene iniciada en el equipo
/// (~/.claude/.credentials.json) y la envía solo a api.anthropic.com. No renueva ni guarda la clave:
/// si caducó, espera a que Claude Code la renueve. Consulta cada 3 minutos como mucho.
/// </summary>
public static class ClaudeLimits
{
    public sealed record Window(string Name, double Pct, DateTimeOffset? ResetsAt);
    public sealed record Data(string Plan, List<Window> Windows, DateTime At);

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    static DateTime _next = DateTime.MinValue, _lastFetch = DateTime.MinValue;
    static bool _limited;
    static int _busy;

    public static Data? Last { get; private set; }

    static string CredPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", ".credentials.json");

    public static bool Available => File.Exists(CredPath);

    /// <summary>Pide datos nuevos si toca (o antes, con <paramref name="soon"/>, al abrir el panel).</summary>
    public static void Refresh(Dispatcher ui, Action changed, bool soon = false)
    {
        var now = DateTime.Now;
        if (!Available) return;
        if (now < _next && !(soon && !_limited && (now - _lastFetch).TotalSeconds > 60)) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        _next = now.AddMinutes(3);
        _lastFetch = now;
        _limited = false;
        Task.Run(async () =>
        {
            try
            {
                var d = await Fetch();
                if (d != null) { Last = d; _ = ui.BeginInvoke(changed); }
            }
            catch (Exception ex) { Log.Error("limites claude", ex); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
    }

    static async Task<Data?> Fetch()
    {
        string token, plan;
        using (var cred = JsonDocument.Parse(await File.ReadAllTextAsync(CredPath)))
        {
            if (!cred.RootElement.TryGetProperty("claudeAiOauth", out var o)) return null;
            token = o.GetProperty("accessToken").GetString() ?? "";
            plan = o.TryGetProperty("subscriptionType", out var st) ? st.GetString() ?? "" : "";
            if (o.TryGetProperty("expiresAt", out var exp) && exp.ValueKind == JsonValueKind.Number &&
                DateTimeOffset.FromUnixTimeMilliseconds(exp.GetInt64()) < DateTimeOffset.UtcNow)
                return null; // caducada: Claude Code la renovará al usarse
        }
        if (token.Length == 0) return null;
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
        req.Headers.Add("Authorization", "Bearer " + token);
        req.Headers.Add("anthropic-beta", "oauth-2025-04-20");
        req.Headers.Add("User-Agent", "azura-shell");
        using var res = await Http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
        {
            if ((int)res.StatusCode == 429) { _next = DateTime.Now.AddMinutes(10); _limited = true; }
            return null;
        }
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var r = doc.RootElement;
        var list = new List<Window>();
        void Add(string key, string name)
        {
            if (!r.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) return;
            double pct = w.TryGetProperty("utilization_precise", out var up) && up.ValueKind == JsonValueKind.Number ? up.GetDouble()
                       : w.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetDouble() : -1;
            if (pct < 0) return;
            DateTimeOffset? reset = w.TryGetProperty("resets_at", out var ra) && ra.ValueKind == JsonValueKind.String &&
                                    DateTimeOffset.TryParse(ra.GetString(), out var dt) ? dt : null;
            list.Add(new Window(name, pct, reset));
        }
        Add("five_hour", "Sesión actual");
        Add("seven_day", "Todos los modelos");
        Add("seven_day_opus", "Solo Opus");
        Add("seven_day_sonnet", "Solo Sonnet");
        if (list.Count == 0) return null;
        return new Data(plan.Length > 0 ? char.ToUpperInvariant(plan[0]) + plan[1..] : "", list, DateTime.Now);
    }

    /// <summary>"Se reinicia en 1 h 20 min" o "Se reinicia el sáb. 20:00".</summary>
    public static string ResetText(DateTimeOffset? t)
    {
        if (t == null) return "";
        var local = t.Value.LocalDateTime;
        var left = local - DateTime.Now;
        if (left.TotalMinutes < 1) return "Se reinicia ahora";
        if (left.TotalHours < 24)
            return left.TotalHours >= 1 ? $"Se reinicia en {(int)left.TotalHours} h {left.Minutes:00} min" : $"Se reinicia en {(int)left.TotalMinutes} min";
        return "Se reinicia el " + local.ToString("ddd HH:mm", new System.Globalization.CultureInfo("es-ES"));
    }
}
