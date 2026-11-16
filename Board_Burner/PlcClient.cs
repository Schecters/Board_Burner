using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NModbus;

namespace Board_Burner
{
    public enum PlcArea { Coil, InputBit, Register }

    /// <summary>
    /// ต่อ PLC (Delta) ผ่าน Modbus TCP ด้วย NModbus — แบบเดียวกับ Themister_Real
    /// Address: M n = Coil n, D n = Holding Register n, X = Input 24576+, Y = Coil 40960+ (X/Y ใส่แบบ word.bit ได้)
    /// </summary>
    public sealed class PlcClient : IDisposable
    {
        private const int ConnectTimeoutMs = 3000;
        private const int IoTimeoutMs = 2000;

        private readonly SemaphoreSlim ioLock = new SemaphoreSlim(1, 1);
        private TcpClient tcp;
        private IModbusMaster master;
        private byte slaveId = 1;

        public bool IsConnected => tcp != null && tcp.Connected && master != null;
        public string Endpoint { get; private set; } = "";

        public async Task ConnectAsync(string ip, int port, int slave)
        {
            Disconnect();

            var client = new TcpClient { SendTimeout = IoTimeoutMs, ReceiveTimeout = IoTimeoutMs };
            try
            {
                Task connect = client.ConnectAsync(ip, port);
                if (await Task.WhenAny(connect, Task.Delay(ConnectTimeoutMs)).ConfigureAwait(false) != connect)
                    throw new TimeoutException($"ต่อ PLC {ip}:{port} ไม่ได้ (หมดเวลา {ConnectTimeoutMs / 1000} วินาที)");
                await connect.ConfigureAwait(false);
            }
            catch
            {
                client.Close();
                throw;
            }

            var m = new ModbusFactory().CreateMaster(client);
            m.Transport.ReadTimeout = IoTimeoutMs;
            m.Transport.WriteTimeout = IoTimeoutMs;

            tcp = client;
            master = m;
            slaveId = (byte)slave;
            Endpoint = $"{ip}:{port}";
        }

        public void Disconnect()
        {
            try { master?.Dispose(); } catch { }
            try { tcp?.Close(); } catch { }
            master = null;
            tcp = null;
        }

        /// <summary>อ่านเป็น bit: Coil / Input = ค่า bit, Register = ค่า &gt; 0</summary>
        public async Task<bool> ReadBitAsync(string address)
        {
            if (!TryParseAddress(address, out ushort addr, out PlcArea area))
                throw new ArgumentException($"PLC address '{address}' ไม่ถูกต้อง");

            return await RunAsync(async m =>
            {
                switch (area)
                {
                    case PlcArea.Coil:
                        return (await m.ReadCoilsAsync(slaveId, addr, 1).ConfigureAwait(false))[0];
                    case PlcArea.InputBit:
                        return (await m.ReadInputsAsync(slaveId, addr, 1).ConfigureAwait(false))[0];
                    default:
                        return (await m.ReadHoldingRegistersAsync(slaveId, addr, 1).ConfigureAwait(false))[0] > 0;
                }
            }).ConfigureAwait(false);
        }

        /// <summary>เขียนค่า: Coil = (value != 0), Register = value</summary>
        public async Task WriteValueAsync(string address, int value)
        {
            if (!TryParseAddress(address, out ushort addr, out PlcArea area))
                throw new ArgumentException($"PLC address '{address}' ไม่ถูกต้อง");
            if (area == PlcArea.InputBit)
                throw new ArgumentException($"'{address}' เป็น Input (X) เขียนไม่ได้");

            await RunAsync(async m =>
            {
                if (area == PlcArea.Register)
                    await m.WriteSingleRegisterAsync(slaveId, addr, unchecked((ushort)value)).ConfigureAwait(false);
                else
                    await m.WriteSingleCoilAsync(slaveId, addr, value != 0).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
        }

        // อ่าน/เขียนทีละคำสั่ง; Error ด้าน Network = ถือว่าหลุด (ให้ watchdog ต่อใหม่)
        private async Task<T> RunAsync<T>(Func<IModbusMaster, Task<T>> action)
        {
            await ioLock.WaitAsync().ConfigureAwait(false);
            try
            {
                IModbusMaster m = master;
                if (m == null || tcp == null || !tcp.Connected) throw new InvalidOperationException("PLC ไม่ได้เชื่อมต่อ");
                try
                {
                    return await action(m).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is SocketException || ex is ObjectDisposedException || ex is TimeoutException)
                {
                    Disconnect();
                    throw new InvalidOperationException("PLC หลุดการเชื่อมต่อ: " + ex.Message, ex);
                }
            }
            finally
            {
                ioLock.Release();
            }
        }

        /// <summary>แปลง Address แบบ Delta (เหมือน TryParseDeltaAddress ใน Themister_Real)</summary>
        public static bool TryParseAddress(string input, out ushort address, out PlcArea area)
        {
            address = 0;
            area = PlcArea.Register;
            if (string.IsNullOrWhiteSpace(input)) return false;
            input = input.Trim().ToUpperInvariant();
            string body = input.Substring(1);

            switch (input[0])
            {
                case 'M':
                    area = PlcArea.Coil;
                    return ushort.TryParse(body, out address);
                case 'D':
                    area = PlcArea.Register;
                    return ushort.TryParse(body, out address);
                case 'Y':
                    area = PlcArea.Coil;
                    return TryWordBit(body, 40960, out address);
                case 'X':
                    area = PlcArea.InputBit;
                    return TryWordBit(body, 24576, out address);
                default:
                    return false;
            }
        }

        private static bool TryWordBit(string body, int baseAddress, out ushort address)
        {
            address = 0;
            int value;
            if (body.Contains("."))
            {
                string[] parts = body.Split('.');
                if (parts.Length != 2 || !ushort.TryParse(parts[0], out ushort word) || !ushort.TryParse(parts[1], out ushort bit) || bit > 15)
                    return false;
                value = baseAddress + word * 16 + bit;
            }
            else
            {
                if (!ushort.TryParse(body, out ushort n)) return false;
                value = baseAddress + n;
            }
            if (value > ushort.MaxValue) return false;
            address = (ushort)value;
            return true;
        }

        public void Dispose() => Disconnect();
    }
}
