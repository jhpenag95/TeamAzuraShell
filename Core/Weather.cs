using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using global::Windows.Devices.Geolocation;

namespace AzuraShell.Core;

/// <summary>Estado del clima, para que el widget muestre carga, error o sin conexión en vez de datos falsos.</summary>
internal enum WeatherState { Loading, Ok, NoLocation, Offline, Error }

internal sealed record WeatherHour(DateTime Time, double Temp, int Code, bool Day, int Rain);
internal sealed record WeatherDay(DateTime Date, double Max, double Min, int Code, int Rain);

/// <summary>Una lectura completa (lo que se muestra y lo que se guarda en caché).</summary>
internal sealed record WeatherData(
    string Place, double Lat, double Lon, DateTime Fetched,
    double Temp, double Feels, int Code, bool Day, int Humidity, double Wind, int Rain, double Max, double Min,
    List<WeatherHour> Hours, List<WeatherDay> Days);

/// <summary>
/// Clima real de Open-Meteo (gratuito para uso no comercial, sin clave; licencia CC BY 4.0, se cita en el widget).
/// Ubicación: la ciudad escrita en Ajustes, o si no hay, la del equipo (servicio de ubicación de Windows, con su
/// permiso; las coordenadas se redondean a ~1 km antes de enviarlas). El nombre del lugar automático sale de
/// BigDataCloud (consulta sin clave desde el propio equipo, como piden sus condiciones).
///  · Caché en disco: al arrancar se muestra la última lectura marcada con su hora, nunca como actual si es vieja.
///  · Se actualiza cada 30 min; si falla, reintenta a los 2, 5 y 15 min, y en cuanto vuelve la red.
///  · Más de 3 h sin actualizar: los datos se muestran como antiguos; más de 12 h: ya no se muestran.
/// </summary>
internal static class Weather
{
    static readonly HttpClient Http = CreateHttp();
    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("AzuraShell/1.0"); // nombre genérico del programa, sin datos del usuario
        return h;
    }

    public static readonly TimeSpan Period = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan OldAfter = TimeSpan.FromHours(3);
    public static readonly TimeSpan HideAfter = TimeSpan.FromHours(12);

    public static WeatherData? Data { get; private set; }
    public static WeatherState State { get; private set; } = WeatherState.Loading;
    public static string Message { get; private set; } = "Cargando el clima…";
    public static event Action? Changed;

    static Settings? _s;
    static bool _busy, _netHooked;
    static int _fails;
    static DateTime _nextTry = DateTime.MinValue;
    static string CacheFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AzuraShell", "clima.json");

    /// <summary>Datos que se pueden mostrar (null si no hay o son demasiado viejos).</summary>
    public static WeatherData? Usable => Data != null && DateTime.Now - Data.Fetched < HideAfter ? Data : null;
    public static bool IsOld => Data != null && DateTime.Now - Data.Fetched > OldAfter;

    /// <summary>Llamado cada minuto por los widgets: actualiza si toca (periodo o reintento).</summary>
    public static void Tick(Settings s)
    {
        if (DateTime.Now >= _nextTry) _ = Refresh(s);
    }

    public static async Task Refresh(Settings s, bool force = false)
    {
        _s = s;
        HookNetwork();
        if (Data == null) LoadCache();
        if (_busy) return;
        if (!force && Data != null && DateTime.Now - Data.Fetched < Period && SameLocation(s) && DateTime.Now < _nextTry) return;
        _busy = true;
        try
        {
            if (Data == null) Set(WeatherState.Loading, "Cargando el clima…");
            var loc = await Locate(s);
            if (loc == null) return; // Locate ya dejó el estado (sin ubicación o error)
            var (lat, lon, place) = loc.Value;
            string url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={lat:0.00}&longitude={lon:0.00}") +
                "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day,precipitation" +
                "&hourly=temperature_2m,weather_code,precipitation_probability,is_day&forecast_hours=25" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=6&timezone=auto";
            var js = await Http.GetStringAsync(url);
            var data = Parse(js, place, lat, lon);
            if (data == null) { Fail(WeatherState.Error, "El servicio del clima respondió con datos no válidos."); return; }
            Data = data;
            _fails = 0;
            _nextTry = DateTime.Now + Period;
            SaveCache();
            Set(WeatherState.Ok, "");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        { Fail(WeatherState.Error, "El servicio del clima pide esperar un poco."); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        { Fail(WeatherState.Offline, NetworkInterface.GetIsNetworkAvailable() ? "No se pudo contactar con el servicio del clima." : "Sin conexión a internet."); }
        catch (Exception ex) { App.Log(ex); Fail(WeatherState.Error, "No se pudo leer el clima."); }
        finally { _busy = false; }
    }

    static void Fail(WeatherState st, string msg)
    {
        _fails++;
        _nextTry = DateTime.Now + (_fails switch { 1 => TimeSpan.FromMinutes(2), 2 => TimeSpan.FromMinutes(5), _ => TimeSpan.FromMinutes(15) });
        Set(st, msg);
    }

    static void Set(WeatherState st, string msg)
    {
        State = st;
        Message = msg;
        Changed?.Invoke();
    }

    static bool SameLocation(Settings s) =>
        Data != null && (string.IsNullOrWhiteSpace(s.WeatherCity)
            ? s.WeatherAuto && s.WeatherAutoLat is double a && Math.Abs(a - Data.Lat) < 0.05
            : string.Equals(s.WeatherResolved, s.WeatherCity.Trim(), StringComparison.OrdinalIgnoreCase) && s.WeatherLat is double b && Math.Abs(b - Data.Lat) < 0.05);

    // ---------------------------------------------------------------- ubicación
    static async Task<(double Lat, double Lon, string Place)?> Locate(Settings s)
    {
        string city = (s.WeatherCity ?? "").Trim();
        if (city.Length > 0)
        {
            if (s.WeatherLat is double lat && s.WeatherLon is double lon && string.Equals(s.WeatherResolved, city, StringComparison.OrdinalIgnoreCase))
                return (lat, lon, s.WeatherLabel ?? city);
            var geo = await Http.GetStringAsync("https://geocoding-api.open-meteo.com/v1/search?count=1&language=es&format=json&name=" + Uri.EscapeDataString(city));
            using var gd = JsonDocument.Parse(geo);
            if (!gd.RootElement.TryGetProperty("results", out var res) || res.ValueKind != JsonValueKind.Array || res.GetArrayLength() == 0)
            {
                Set(WeatherState.NoLocation, $"No encontré «{city}». Revisa el nombre en Azura → Widgets.");
                _nextTry = DateTime.Now + Period;
                return null;
            }
            var r0 = res[0];
            lat = r0.GetProperty("latitude").GetDouble();
            lon = r0.GetProperty("longitude").GetDouble();
            string label = r0.TryGetProperty("name", out var n) ? n.GetString() ?? city : city;
            s.WeatherLat = lat; s.WeatherLon = lon; s.WeatherResolved = city; s.WeatherLabel = label;
            s.Save();
            return (lat, lon, label);
        }
        if (!s.WeatherAuto)
        {
            Set(WeatherState.NoLocation, "Escribe tu ciudad o activa la ubicación automática en Azura → Widgets.");
            _nextTry = DateTime.Now + Period;
            return null;
        }
        // ubicación del equipo (se vuelve a pedir cada 3 h como mucho)
        if (s.WeatherAutoLat is double alat && s.WeatherAutoLon is double alon && s.WeatherAutoAt is DateTime at && DateTime.Now - at < TimeSpan.FromHours(3))
            return (alat, alon, s.WeatherAutoLabel ?? "Tu ubicación");
        var pos = await DevicePosition();
        if (pos == null)
        {
            if (s.WeatherAutoLat is double olat && s.WeatherAutoLon is double olon) return (olat, olon, s.WeatherAutoLabel ?? "Tu ubicación"); // la última conocida
            Set(WeatherState.NoLocation, "La ubicación de Windows está desactivada para apps de escritorio. Actívala o escribe tu ciudad en Azura → Widgets.");
            _nextTry = DateTime.Now + Period;
            return null;
        }
        double plat = Math.Round(pos.Value.Lat, 2), plon = Math.Round(pos.Value.Lon, 2); // ~1 km: suficiente para el clima
        string place = await PlaceName(plat, plon) ?? "Tu ubicación";
        s.WeatherAutoLat = plat; s.WeatherAutoLon = plon; s.WeatherAutoLabel = place; s.WeatherAutoAt = DateTime.Now;
        s.Save();
        return (plat, plon, place);
    }

    static async Task<(double Lat, double Lon)?> DevicePosition()
    {
        try
        {
            if (await Geolocator.RequestAccessAsync() != GeolocationAccessStatus.Allowed) return null;
            var g = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            var p = await g.GetGeopositionAsync(TimeSpan.FromHours(1), TimeSpan.FromSeconds(10));
            return (p.Coordinate.Point.Position.Latitude, p.Coordinate.Point.Position.Longitude);
        }
        catch { return null; }
    }

    static async Task<string?> PlaceName(double lat, double lon)
    {
        try
        {
            var js = await Http.GetStringAsync(FormattableString.Invariant(
                $"https://api.bigdatacloud.net/data/reverse-geocode-client?latitude={lat:0.00}&longitude={lon:0.00}&localityLanguage=es"));
            using var d = JsonDocument.Parse(js);
            foreach (var k in new[] { "city", "locality", "principalSubdivision" })
                if (d.RootElement.TryGetProperty(k, out var v) && v.GetString() is { Length: > 0 } s) return s;
        }
        catch { }
        return null;
    }

    // ---------------------------------------------------------------- lectura
    /// <summary>Convierte la respuesta; null si falta algo esencial (no se inventa ningún dato).</summary>
    static WeatherData? Parse(string js, string place, double lat, double lon)
    {
        try
        {
            using var d = JsonDocument.Parse(js);
            var root = d.RootElement;
            if (!root.TryGetProperty("current", out var c) || !root.TryGetProperty("daily", out var daily)) return null;
            double Num(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
            double temp = Num(c, "temperature_2m");
            int code = (int)Num(c, "weather_code");
            if (double.IsNaN(temp) || double.IsNaN(Num(c, "weather_code"))) return null;
            int utcOff = root.TryGetProperty("utc_offset_seconds", out var off) ? off.GetInt32() : 0;

            var hours = new List<WeatherHour>();
            if (root.TryGetProperty("hourly", out var h) && h.TryGetProperty("time", out var ht))
            {
                var hT = h.GetProperty("temperature_2m"); var hC = h.GetProperty("weather_code");
                var hP = h.TryGetProperty("precipitation_probability", out var pp) ? pp : default;
                var hD = h.TryGetProperty("is_day", out var dd) ? dd : default;
                var nowLocal = DateTime.UtcNow.AddSeconds(utcOff);
                for (int i = 0; i < ht.GetArrayLength(); i++)
                {
                    var t = DateTime.Parse(ht[i].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                    if (t < nowLocal.AddMinutes(-59)) continue;
                    if (hT[i].ValueKind != JsonValueKind.Number || hC[i].ValueKind != JsonValueKind.Number) continue;
                    int rain = hP.ValueKind == JsonValueKind.Array && hP[i].ValueKind == JsonValueKind.Number ? hP[i].GetInt32() : -1;
                    bool day = hD.ValueKind != JsonValueKind.Array || hD[i].ValueKind != JsonValueKind.Number || hD[i].GetInt32() == 1;
                    hours.Add(new WeatherHour(t, hT[i].GetDouble(), hC[i].GetInt32(), day, rain));
                }
            }
            var days = new List<WeatherDay>();
            var dt = daily.GetProperty("time");
            var dMax = daily.GetProperty("temperature_2m_max"); var dMin = daily.GetProperty("temperature_2m_min"); var dC = daily.GetProperty("weather_code");
            var dP = daily.TryGetProperty("precipitation_probability_max", out var dpp) ? dpp : default;
            for (int i = 0; i < dt.GetArrayLength(); i++)
            {
                if (dMax[i].ValueKind != JsonValueKind.Number || dMin[i].ValueKind != JsonValueKind.Number || dC[i].ValueKind != JsonValueKind.Number) continue;
                int rain = dP.ValueKind == JsonValueKind.Array && dP[i].ValueKind == JsonValueKind.Number ? dP[i].GetInt32() : -1;
                days.Add(new WeatherDay(DateTime.Parse(dt[i].GetString()!, System.Globalization.CultureInfo.InvariantCulture), dMax[i].GetDouble(), dMin[i].GetDouble(), dC[i].GetInt32(), rain));
            }
            if (days.Count == 0) return null;
            double feels = Num(c, "apparent_temperature");
            double hum = Num(c, "relative_humidity_2m"), wind = Num(c, "wind_speed_10m");
            return new WeatherData(place, lat, lon, DateTime.Now,
                temp, double.IsNaN(feels) ? temp : feels, code, Num(c, "is_day") != 0,
                double.IsNaN(hum) ? -1 : (int)hum, double.IsNaN(wind) ? -1 : wind,
                hours.Count > 0 ? hours[0].Rain : days[0].Rain, days[0].Max, days[0].Min, hours, days);
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- caché y red
    static void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(Data));
        }
        catch { }
    }

    static void LoadCache()
    {
        try
        {
            if (!File.Exists(CacheFile)) return;
            var d = JsonSerializer.Deserialize<WeatherData>(File.ReadAllText(CacheFile));
            if (d == null || d.Days == null || d.Hours == null || DateTime.Now - d.Fetched > HideAfter) return;
            Data = d;
            _nextTry = d.Fetched + Period; // reciente: no hace falta pedirlo otra vez al arrancar
            Set(WeatherState.Ok, "");   // los widgets ya abiertos se redibujan con la última lectura
        }
        catch { }
    }

    /// <summary>Al volver la conexión, reintenta enseguida si lo último falló.</summary>
    static void HookNetwork()
    {
        if (_netHooked) return;
        _netHooked = true;
        NetworkChange.NetworkAvailabilityChanged += (_, e) =>
        {
            if (!e.IsAvailable || _s == null || State == WeatherState.Ok) return;
            var s = _s;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => { await Task.Delay(3000); _nextTry = DateTime.MinValue; await Refresh(s, force: true); });
        };
    }

    /// <summary>Descripción del código WMO.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "Despejado",
        1 => "Casi despejado",
        2 => "Parcialmente nublado",
        3 => "Nublado",
        45 or 48 => "Niebla",
        51 or 53 or 55 => "Llovizna",
        56 or 57 => "Llovizna helada",
        61 or 63 => "Lluvia",
        65 => "Lluvia fuerte",
        66 or 67 => "Lluvia helada",
        71 or 73 or 75 or 77 => "Nieve",
        80 or 81 => "Chubascos",
        82 => "Chubascos fuertes",
        85 or 86 => "Chubascos de nieve",
        95 => "Tormenta",
        96 or 99 => "Tormenta con granizo",
        _ => "—",
    };

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "ahora";
        if (d.TotalMinutes < 60) return $"hace {(int)d.TotalMinutes} min";
        return $"hace {(int)d.TotalHours} h";
    }
}
