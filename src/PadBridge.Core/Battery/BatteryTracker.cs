using PadBridge.Core.Input;

namespace PadBridge.Core.Battery;

public enum ChargeIndicator { None, Charging, Estimated }

/// <summary>O que a interface mostra: número + raio (ou nada), e se é uma leitura antiga.</summary>
public sealed record BatteryDisplay(int? Percent, ChargeIndicator Charge, bool Connected, bool Full, DateTime? LastReadAt)
{
    public static readonly BatteryDisplay Unknown = new(null, ChargeIndicator.None, false, false, null);

    /// <summary>Texto curto: "72%", "N/D" ou "…" (ainda lendo).</summary>
    public string Text => Percent is { } p ? $"{p}%" : Connected ? (LastReadAt is null ? "…" : "N/D") : "N/D";

    /// <summary>Texto do tooltip (bandeja e interface).</summary>
    public string Tooltip
    {
        get
        {
            var parts = new List<string>();
            parts.Add(Text);
            if (Charge == ChargeIndicator.Charging) parts.Add(Full ? "carregado" : "carregando");
            if (Charge == ChargeIndicator.Estimated) parts.Add("carga estimada");
            if (!Connected) parts.Add(LastReadAt is { } at ? $"desconectado, última leitura {Ago(at)}" : "desconectado");
            return string.Join(" · ", parts);
        }
    }

    private static string Ago(DateTime at)
    {
        var d = DateTime.Now - at;
        if (d.TotalMinutes < 1) return "agora";
        if (d.TotalMinutes < 60) return $"há {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24) return $"há {(int)d.TotalHours} h";
        return at.ToString("dd/MM HH:mm");
    }
}

/// <summary>
/// Guarda as leituras de bateria (feitas a cada 15–30 s, fora do loop de input) e decide o que mostrar.
/// Quando o controle não informa que está carregando, estima pela subida do nível ao longo do tempo.
/// </summary>
public sealed class BatteryTracker
{
    private readonly object _lock = new();
    private readonly List<(DateTime at, int pct)> _history = new();
    private BatteryReading? _last;
    private int? _lastKnownPercent;
    private DateTime? _lastReadAt;
    private bool _connected;

    public event Action<BatteryDisplay>? Changed;

    public BatteryDisplay Current { get; private set; } = BatteryDisplay.Unknown;

    public void OnReading(BatteryReading r)
    {
        lock (_lock)
        {
            _connected = true;
            _last = r;
            _lastReadAt = r.At;
            if (r.Percent is { } p)
            {
                _lastKnownPercent = p;
                _history.Add((r.At, p));
                _history.RemoveAll(h => r.At - h.at > TimeSpan.FromMinutes(20));
            }
            if (r.Status is PowerStatus.Charging or PowerStatus.Charged) _history.Clear();
            Publish();
        }
    }

    public void OnConnected()
    {
        lock (_lock) { _connected = true; Publish(); }
    }

    public void OnDisconnected()
    {
        lock (_lock)
        {
            _connected = false;
            _history.Clear();
            Publish();
        }
    }

    /// <summary>Troca de controle: zera tudo.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _history.Clear();
            _last = null; _lastKnownPercent = null; _lastReadAt = null; _connected = false;
            Publish();
        }
    }

    private void Publish()
    {
        var charge = ChargeIndicator.None;
        var full = false;
        if (_connected && _last is { } r)
        {
            if (r.Status == PowerStatus.Charging) charge = ChargeIndicator.Charging;
            else if (r.Status == PowerStatus.Charged) { charge = ChargeIndicator.Charging; full = true; }
            else if (IsRising()) charge = ChargeIndicator.Estimated;
        }
        var d = new BatteryDisplay(_lastKnownPercent, charge, _connected, full, _lastReadAt);
        if (d == Current) return;
        Current = d;
        Changed?.Invoke(d);
    }

    /// <summary>Subida consistente: pelo menos +2 pontos sem nenhuma queda, em 2+ leituras distintas.</summary>
    private bool IsRising()
    {
        if (_history.Count < 2) return false;
        int first = _history[0].pct, prev = first;
        foreach (var (_, pct) in _history)
        {
            if (pct < prev) return false;
            prev = pct;
        }
        return prev - first >= 2;
    }
}
