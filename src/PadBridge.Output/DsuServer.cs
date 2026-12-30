using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using PadBridge.Core;
using PadBridge.Core.Mapping;
using PadBridge.Core.Output;

namespace PadBridge.Output;

/// <summary>Estado de bateria no formato do protocolo DSU.</summary>
public enum DsuBattery : byte
{
    NotApplicable = 0x00, Dying = 0x01, Low = 0x02, Medium = 0x03, High = 0x04, Full = 0x05,
    Charging = 0xEE, Charged = 0xEF,
}

/// <summary>
/// Servidor DSU ("Cemuhook"): entrega botões, sticks e movimento (giroscópio + acelerômetro) para emuladores
/// como Cemu, Ryujinx, Dolphin e Citra, por UDP em 127.0.0.1:26760. Não precisa de driver.
/// Só o slot 0 é usado: o controle físico ativo.
/// </summary>
public sealed class DsuServer : IDisposable
{
    public const int DefaultPort = 26760;
    private const ushort ProtocolVersion = 1001;
    private const uint MsgVersion = 0x100000, MsgPorts = 0x100001, MsgData = 0x100002;
    private const int HeaderSize = 16;
    private const int DataPacketSize = 100;
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(5);
    private static readonly byte[] Mac = { 0x50, 0x42, 0x44, 0x53, 0x55, 0x00 };   // fixo e fictício: "PBDSU"

    private readonly object _lock = new();
    private readonly Dictionary<IPEndPoint, DateTime> _clients = new();
    private readonly byte[] _data = new byte[DataPacketSize];
    private readonly uint _serverId = (uint)Random.Shared.Next();
    private UdpClient? _udp;
    private Thread? _thread;
    private uint _packetNumber;
    private bool _connected;
    private bool _wireless = true;
    private DsuBattery _battery = DsuBattery.NotApplicable;

    public int Port { get; private set; } = DefaultPort;
    public bool IsRunning => _udp is not null;
    public string? Error { get; private set; }

    /// <summary>
    /// Do SDL para o DSU (pitch, yaw, roll). O roll do SDL tem o sinal oposto ao que os emuladores esperam
    /// (testado no 8BitDo Ultimate 2: inclinar como volante para a direita mirava para a esquerda).
    /// </summary>
    public static readonly Vector3 SdlToDsuGyro = new(1, 1, -1);

    /// <summary>Sinal de cada eixo (1 ou -1) por cima da conversão: as opções de inverter do usuário.</summary>
    public Vector3 GyroSign { get; set; } = new(1, 1, 1);
    public Vector3 AccelSign { get; set; } = new(-1, -1, -1);

    /// <summary>Desvio do giroscópio parado (rad/s, eixos do SDL), medido pela calibração e descontado.</summary>
    public Vector3 GyroBias { get; set; }

    /// <summary>Multiplicador de sensibilidade (1 = como o controle mede).</summary>
    public float GyroScale { get; set; } = 1f;

    /// <summary>Giroscópio em graus/s exatamente como sai para os emuladores (pitch, yaw, roll).</summary>
    public Vector3 GyroDegrees(Vector3 gyroRadPerSec) =>
        (gyroRadPerSec - GyroBias) * (180f / MathF.PI) * SdlToDsuGyro * GyroSign * GyroScale;

    public int ClientCount
    {
        get { lock (_lock) return _clients.Count; }
    }

    public void Start(int port = DefaultPort)
    {
        lock (_lock)
        {
            if (_udp is not null && Port == port) return;
            StopInternal();
            Port = port;
            try
            {
                var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                // Sem isso, um cliente que fecha gera ICMP "port unreachable" e o Receive seguinte lança exceção.
                const int SIO_UDP_CONNRESET = -1744830452;
                try { udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { }
                _udp = udp;
                Error = null;
                _thread = new Thread(() => ReceiveLoop(udp)) { IsBackground = true, Name = "DSU" };
                _thread.Start();
                Log.Info($"Servidor DSU ouvindo em 127.0.0.1:{port}");
            }
            catch (SocketException ex)
            {
                Error = ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? $"A porta {port} já está em uso (outro servidor DSU aberto, como DS4Windows ou BetterJoy?)."
                    : ex.Message;
                Log.Warn("Servidor DSU não iniciou: " + Error);
            }
        }
    }

    public void Stop()
    {
        lock (_lock) StopInternal();
    }

    private void StopInternal()
    {
        if (_udp is null) return;
        try { _udp.Dispose(); } catch { }
        _udp = null;
        _thread = null;
        _clients.Clear();
        Log.Info("Servidor DSU parado.");
    }

    public void SetDevice(bool connected, bool wireless, DsuBattery battery)
    {
        lock (_lock)
        {
            _connected = connected;
            _wireless = wireless;
            _battery = battery;
        }
    }

    public static DsuBattery BatteryFrom(int? percent, bool charging, bool charged)
    {
        if (charged) return DsuBattery.Charged;
        if (charging) return DsuBattery.Charging;
        return percent switch
        {
            null => DsuBattery.NotApplicable,
            <= 5 => DsuBattery.Dying,
            <= 25 => DsuBattery.Low,
            <= 60 => DsuBattery.Medium,
            < 95 => DsuBattery.High,
            _ => DsuBattery.Full,
        };
    }

    /// <summary>Envia um quadro aos clientes inscritos. Giroscópio em rad/s e acelerômetro em m/s² (convenção do SDL3).</summary>
    public void Update(PadState pad, Vector3 gyroRadPerSec, Vector3 accelMs2, long timestampUs)
    {
        UdpClient? udp;
        IPEndPoint[] targets;
        lock (_lock)
        {
            udp = _udp;
            if (udp is null || _clients.Count == 0) return;
            var now = DateTime.UtcNow;
            foreach (var expired in _clients.Where(kv => now - kv.Value > ClientTimeout).Select(kv => kv.Key).ToList())
                _clients.Remove(expired);
            if (_clients.Count == 0) return;
            targets = _clients.Keys.ToArray();

            const float Gravity = 9.80665f;
            var gyro = GyroDegrees(gyroRadPerSec);
            var accel = accelMs2 / Gravity * AccelSign;
            BuildData(_data, pad, gyro, accel, (ulong)timestampUs);
        }
        foreach (var ep in targets)
        {
            try { udp.Send(_data, _data.Length, ep); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        }
    }

    // ---------- Recepção ----------

    private void ReceiveLoop(UdpClient udp)
    {
        var any = new IPEndPoint(IPAddress.Any, 0);
        while (true)
        {
            byte[] msg;
            try { msg = udp.Receive(ref any); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.Interrupted or SocketError.OperationAborted) { return; }
            catch (SocketException) { continue; }

            try { Handle(udp, msg, new IPEndPoint(any.Address, any.Port)); }
            catch (Exception ex) { Log.Warn("DSU: pacote inválido: " + ex.Message); }
        }
    }

    private void Handle(UdpClient udp, byte[] msg, IPEndPoint from)
    {
        if (!TryParseClientPacket(msg, out uint type, out var payload)) return;

        switch (type)
        {
            case MsgVersion:
            {
                var reply = NewPacket(MsgVersion, 2);
                BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(HeaderSize + 4), ProtocolVersion);
                Send(udp, Seal(reply), from);
                break;
            }
            case MsgPorts:
            {
                if (payload.Length < 4) return;
                int count = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(payload), 0, 4);
                for (int i = 0; i < count && 4 + i < payload.Length; i++)
                {
                    byte slot = payload[4 + i];
                    if (slot > 3) continue;
                    var reply = NewPacket(MsgPorts, 12);
                    lock (_lock) WriteSharedBeginning(reply.AsSpan(HeaderSize + 4), slot);
                    reply[HeaderSize + 4 + 11] = 0;   // na resposta de portas, o último byte é sempre zero
                    Send(udp, Seal(reply), from);
                }
                break;
            }
            case MsgData:
            {
                // flags: 0 = todos os slots; bit 0 = por slot; bit 1 = por MAC. Só existe o slot 0.
                byte flags = payload.Length > 0 ? payload[0] : (byte)0;
                byte slot = payload.Length > 1 ? payload[1] : (byte)0;
                bool wantsUs = flags == 0
                               || ((flags & 1) != 0 && slot == 0)
                               || ((flags & 2) != 0 && payload.Length >= 8 && payload.AsSpan(2, 6).SequenceEqual(Mac));
                if (!wantsUs) return;
                lock (_lock)
                {
                    bool isNew = !_clients.ContainsKey(from);
                    _clients[from] = DateTime.UtcNow;
                    if (isNew) Log.Info($"DSU: cliente conectado {from}");
                }
                break;
            }
        }
    }

    private static void Send(UdpClient udp, byte[] packet, IPEndPoint to)
    {
        try { udp.Send(packet, packet.Length, to); }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    // ---------- Formato dos pacotes ----------

    /// <summary>Valida o cabeçalho "DSUC" e o CRC32 de um pacote do cliente.</summary>
    internal static bool TryParseClientPacket(byte[] msg, out uint type, out byte[] payload)
    {
        type = 0;
        payload = Array.Empty<byte>();
        if (msg.Length < HeaderSize + 4) return false;
        if (msg[0] != 'D' || msg[1] != 'S' || msg[2] != 'U' || msg[3] != 'C') return false;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(6));
        if (HeaderSize + length > msg.Length || length < 4) return false;

        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(8));
        var copy = msg.AsSpan(0, HeaderSize + length).ToArray();
        copy.AsSpan(8, 4).Clear();
        if (Crc32.Compute(copy) != crc) return false;

        type = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(HeaderSize));
        payload = msg.AsSpan(HeaderSize + 4, length - 4).ToArray();
        return true;
    }

    private byte[] NewPacket(uint type, int payloadSize)
    {
        var p = new byte[HeaderSize + 4 + payloadSize];
        "DSUS"u8.CopyTo(p);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4), ProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(6), (ushort)(p.Length - HeaderSize));
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), _serverId);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(HeaderSize), type);
        return p;
    }

    private static byte[] Seal(byte[] p)
    {
        p.AsSpan(8, 4).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), Crc32.Compute(p));
        return p;
    }

    /// <summary>Início comum das respostas de porta e de dados (11 bytes) mais 1 byte final/conectado.</summary>
    private void WriteSharedBeginning(Span<byte> s, byte slot)
    {
        bool ours = slot == 0 && _connected;
        s[0] = slot;
        s[1] = (byte)(ours ? 2 : 0);          // 0 = desconectado, 2 = conectado
        s[2] = (byte)(ours ? 2 : 0);          // 2 = giroscópio completo
        s[3] = (byte)(ours ? (_wireless ? 2 : 1) : 0); // 1 = USB, 2 = Bluetooth
        if (ours) Mac.CopyTo(s[4..10]);
        s[10] = (byte)(ours ? _battery : DsuBattery.NotApplicable);
        s[11] = (byte)(ours ? 1 : 0);
    }

    private void BuildData(byte[] p, PadState pad, Vector3 gyroDeg, Vector3 accelG, ulong timestampUs)
    {
        Array.Clear(p);
        "DSUS"u8.CopyTo(p);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4), ProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(6), DataPacketSize - HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), _serverId);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(16), MsgData);

        var s = p.AsSpan(20);
        WriteSharedBeginning(s, 0);                                   // 20..31
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], _packetNumber++);  // 32..35

        // Posições, não nomes: "Y" do DSU = botão da esquerda, "B" = de baixo, "A" = da direita, "X" = de cima.
        byte b1 = 0, b2 = 0;
        if (pad[PadControl.DLeft]) b1 |= 0x80;
        if (pad[PadControl.DDown]) b1 |= 0x40;
        if (pad[PadControl.DRight]) b1 |= 0x20;
        if (pad[PadControl.DUp]) b1 |= 0x10;
        if (pad[PadControl.Start]) b1 |= 0x08;
        if (pad[PadControl.RS]) b1 |= 0x04;
        if (pad[PadControl.LS]) b1 |= 0x02;
        if (pad[PadControl.Back]) b1 |= 0x01;
        if (pad[PadControl.X]) b2 |= 0x80;
        if (pad[PadControl.A]) b2 |= 0x40;
        if (pad[PadControl.B]) b2 |= 0x20;
        if (pad[PadControl.Y]) b2 |= 0x10;
        if (pad[PadControl.RB]) b2 |= 0x08;
        if (pad[PadControl.LB]) b2 |= 0x04;
        bool rt = pad[PadControl.RT] || pad.RightTrigger > 0.5f;
        bool lt = pad[PadControl.LT] || pad.LeftTrigger > 0.5f;
        if (rt) b2 |= 0x02;
        if (lt) b2 |= 0x01;

        s[16] = b1;                                                    // 36
        s[17] = b2;                                                    // 37
        s[18] = (byte)(pad[PadControl.Guide] ? 1 : 0);                 // 38
        s[19] = (byte)(pad[PadControl.Touchpad] ? 1 : 0);              // 39
        s[20] = Axis(pad.LeftX);                                       // 40..43, Y para cima = 255
        s[21] = Axis(pad.LeftY);
        s[22] = Axis(pad.RightX);
        s[23] = Axis(pad.RightY);
        s[24] = Full(pad[PadControl.DLeft]);                           // 44..55: botões "analógicos"
        s[25] = Full(pad[PadControl.DDown]);
        s[26] = Full(pad[PadControl.DRight]);
        s[27] = Full(pad[PadControl.DUp]);
        s[28] = Full(pad[PadControl.X]);
        s[29] = Full(pad[PadControl.A]);
        s[30] = Full(pad[PadControl.B]);
        s[31] = Full(pad[PadControl.Y]);
        s[32] = Full(pad[PadControl.RB]);
        s[33] = Full(pad[PadControl.LB]);
        s[34] = pad[PadControl.RT] ? (byte)255 : Trigger(pad.RightTrigger);
        s[35] = pad[PadControl.LT] ? (byte)255 : Trigger(pad.LeftTrigger);
        // 56..67: dois toques no touchpad, sem uso.
        BinaryPrimitives.WriteUInt64LittleEndian(s[48..], timestampUs);        // 68..75
        BinaryPrimitives.WriteSingleLittleEndian(s[56..], accelG.X);           // 76..87: acelerômetro (g)
        BinaryPrimitives.WriteSingleLittleEndian(s[60..], accelG.Y);
        BinaryPrimitives.WriteSingleLittleEndian(s[64..], accelG.Z);
        BinaryPrimitives.WriteSingleLittleEndian(s[68..], gyroDeg.X);          // 88..99: giroscópio (graus/s)
        BinaryPrimitives.WriteSingleLittleEndian(s[72..], gyroDeg.Y);
        BinaryPrimitives.WriteSingleLittleEndian(s[76..], gyroDeg.Z);

        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), Crc32.Compute(p));
    }

    private static byte Axis(float v) => (byte)Math.Clamp(MathF.Round((v + 1f) * 127.5f), 0, 255);
    private static byte Trigger(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0, 255);
    private static byte Full(bool b) => b ? (byte)255 : (byte)0;

    public void Dispose() => Stop();
}

/// <summary>CRC-32 (IEEE 802.3), o mesmo usado pelo protocolo DSU.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}
