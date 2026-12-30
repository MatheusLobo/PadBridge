using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using PadBridge.Core.Mapping;
using PadBridge.Core.Output;
using PadBridge.Output;
using Xunit;

namespace PadBridge.Mapping.Tests;

/// <summary>Conversa com o servidor DSU como um emulador faria (pacotes "DSUC" com CRC32).</summary>
public class DsuServerTests
{
    private static byte[] ClientPacket(uint type, byte[] payload)
    {
        var p = new byte[16 + 4 + payload.Length];
        "DSUC"u8.CopyTo(p);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4), 1001);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(6), (ushort)(p.Length - 16));
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), 1234);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(16), type);
        payload.CopyTo(p, 20);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), Crc32.Compute(p));
        return p;
    }

    private static void AssertValidServerPacket(byte[] p, uint type)
    {
        Assert.Equal("DSUS"u8.ToArray(), p[..4]);
        Assert.Equal(p.Length - 16, BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(6)));
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8));
        var copy = (byte[])p.Clone();
        copy.AsSpan(8, 4).Clear();
        Assert.Equal(Crc32.Compute(copy), crc);
        Assert.Equal(type, BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(16)));
    }

    private static byte[] Receive(UdpClient c)
    {
        var task = c.ReceiveAsync();
        Assert.True(task.Wait(TimeSpan.FromSeconds(2)), "o servidor DSU não respondeu");
        return task.Result.Buffer;
    }

    [Fact]
    public void Crc32MatchesKnownValue() =>
        Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));

    [Fact]
    public void ServerAnswersVersionPortsAndStreamsData()
    {
        const int port = 26799;
        using var server = new DsuServer();
        server.Start(port);
        Assert.True(server.IsRunning, server.Error);
        server.SetDevice(connected: true, wireless: true, DsuBattery.High);

        using var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var to = new IPEndPoint(IPAddress.Loopback, port);

        // Versão do protocolo
        client.Send(ClientPacket(0x100000, Array.Empty<byte>()), to);
        var version = Receive(client);
        AssertValidServerPacket(version, 0x100000);
        Assert.Equal(1001, BinaryPrimitives.ReadUInt16LittleEndian(version.AsSpan(20)));

        // Informação das portas 0 e 1
        var ports = new byte[6];
        BinaryPrimitives.WriteInt32LittleEndian(ports, 2);
        ports[4] = 0; ports[5] = 1;
        client.Send(ClientPacket(0x100001, ports), to);
        var slot0 = Receive(client);
        var slot1 = Receive(client);
        AssertValidServerPacket(slot0, 0x100001);
        Assert.Equal(32, slot0.Length);
        Assert.Equal(2, slot0[21]);   // conectado
        Assert.Equal(2, slot0[22]);   // giroscópio completo
        Assert.Equal((byte)DsuBattery.High, slot0[30]);
        Assert.Equal(0, slot1[21]);   // slot 1 vazio

        // Inscrição nos dados (todos os slots)
        client.Send(ClientPacket(0x100002, new byte[8]), to);
        SpinWait.SpinUntil(() => server.ClientCount == 1, 2000);
        Assert.Equal(1, server.ClientCount);

        var pad = new PadState { LeftX = 1f, LeftY = 1f, RightTrigger = 1f };
        pad[PadControl.A] = true;
        pad[PadControl.DUp] = true;
        pad[PadControl.Guide] = true;
        var gyro = new Vector3(MathF.PI, 0, -MathF.PI / 2);   // rad/s
        var accel = new Vector3(0, 9.80665f, 0);              // m/s²
        server.Update(pad, gyro, accel, 123_456);

        var data = Receive(client);
        Assert.Equal(100, data.Length);
        AssertValidServerPacket(data, 0x100002);
        Assert.Equal(1, data[31]);                    // conectado
        Assert.Equal(0x10, data[36]);                 // D-pad ↑
        Assert.Equal(0x40 | 0x02, data[37]);          // botão de baixo (A) + R2
        Assert.Equal(1, data[38]);                    // Home
        Assert.Equal(255, data[40]);                  // LX à direita
        Assert.Equal(255, data[41]);                  // LY para cima
        Assert.Equal(128, data[42]);                  // RX no centro
        Assert.Equal(255, data[54]);                  // R2 analógico (44..47 D-pad, 48..51 face, 52 R1, 53 L1, 54 R2, 55 L2)
        Assert.Equal(123_456ul, BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(68)));
        Assert.Equal(-1f, BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(80)), 3);    // acel. Y (sinal padrão -1)
        Assert.Equal(180f, BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(88)), 2);   // pitch em graus/s
        Assert.Equal(90f, BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(96)), 2);    // roll (sinal do SDL invertido)
    }

    [Fact]
    public void BadCrcIsIgnored()
    {
        var p = ClientPacket(0x100000, Array.Empty<byte>());
        p[9] ^= 0xFF;
        Assert.False(DsuServer.TryParseClientPacket(p, out _, out _));
        p[9] ^= 0xFF;
        Assert.True(DsuServer.TryParseClientPacket(p, out var type, out _));
        Assert.Equal(0x100000u, type);
    }

    [Fact]
    public void Gyro_roll_is_flipped_from_sdl_and_user_signs_apply_on_top()
    {
        using var dsu = new DsuServer();
        var rad = new System.Numerics.Vector3(1, 1, 1);
        var deg = dsu.GyroDegrees(rad);
        Assert.True(deg.X > 0 && deg.Y > 0 && deg.Z < 0);
        dsu.GyroSign = new System.Numerics.Vector3(-1, -1, -1);
        deg = dsu.GyroDegrees(rad);
        Assert.True(deg.X < 0 && deg.Y < 0 && deg.Z > 0);
    }

    [Fact]
    public void Gyro_bias_is_subtracted_and_scale_multiplies()
    {
        using var dsu = new DsuServer { GyroBias = new Vector3(0.1f, 0, 0), GyroScale = 2f };
        var deg = dsu.GyroDegrees(new Vector3(0.1f, 0, 0));
        Assert.Equal(0f, deg.X, 3);
        deg = dsu.GyroDegrees(new Vector3(0.1f + MathF.PI, 0, 0));
        Assert.Equal(360f, deg.X, 2);
    }
}
