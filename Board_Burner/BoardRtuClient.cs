using System;
using System.Diagnostics;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;

namespace Board_Burner
{
    /// <summary>board ตอบ Exception (FC | 0x80) หรือคำตอบผิดรูปแบบ — ไม่ส่งซ้ำ</summary>
    public sealed class BoardException : Exception
    {
        public BoardException(string message, bool retryable = false) : base(message) { Retryable = retryable; }

        /// <summary>true = คำตอบเสีย (CRC ผิด / ไม่ใช่ของเรา) ลองส่งซ้ำได้, false = board ตอบ Exception มาจริง</summary>
        public bool Retryable { get; }
    }

    /// <summary>
    /// Modbus RTU master บน COM port (ผ่าน UC232A → UT-2201 → RS485)
    /// รองรับ FC03 (Read Holding Registers) และ FC10 (Write Multiple Registers)
    /// </summary>
    public sealed class BoardRtuClient : IDisposable
    {
        private readonly object ioLock = new object();
        private SerialPort port;

        public byte SlaveId { get; set; } = 1;
        public int TimeoutMs { get; set; } = 1000;
        public int Retries { get; set; } = 2;

        public bool IsOpen
        {
            get { try { return port != null && port.IsOpen; } catch { return false; } }
        }

        public string PortName => port?.PortName ?? "";

        public void Open(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits)
        {
            lock (ioLock)
            {
                Close();
                var p = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
                {
                    ReadTimeout = 50,
                    WriteTimeout = 1000,
                    Handshake = Handshake.None,
                    DtrEnable = true,   // UT-2201 ดึงไฟจากขา DTR/RTS
                    RtsEnable = true,
                };
                try
                {
                    p.Open();
                }
                catch
                {
                    p.Dispose();
                    throw;
                }
                port = p;
            }
        }

        public void Close()
        {
            lock (ioLock)
            {
                try { port?.Close(); } catch { }
                try { port?.Dispose(); } catch { }
                port = null;
            }
        }

        public void Dispose() => Close();

        // ---------------- คำสั่ง ----------------

        public Task<ushort[]> ReadHoldingAsync(ushort address, ushort count)
        {
            return Task.Run(() =>
            {
                byte[] req = BuildReadHolding(SlaveId, address, count);
                byte[] resp = Transact(req, 5 + count * 2);
                if (resp[2] != count * 2) throw new BoardException($"board ตอบจำนวน byte ไม่ตรง ({resp[2]} แทน {count * 2})");
                var values = new ushort[count];
                for (int i = 0; i < count; i++) values[i] = (ushort)((resp[3 + i * 2] << 8) | resp[4 + i * 2]);
                return values;
            });
        }

        public Task WriteMultipleAsync(ushort address, ushort[] values)
        {
            return Task.Run(() =>
            {
                byte[] req = BuildWriteMultiple(SlaveId, address, values);
                byte[] resp = Transact(req, 8);
                // คำตอบรับ = slave, 10, addr, qty เหมือนคำสั่ง
                for (int i = 2; i < 6; i++)
                    if (resp[i] != req[i]) throw new BoardException("board ตอบรับ address / จำนวน ไม่ตรงกับที่ส่ง");
            });
        }

        // ---------------- สร้างเฟรม ----------------

        public static byte[] BuildReadHolding(byte slave, ushort address, ushort count)
        {
            if (count < 1 || count > 125) throw new ArgumentOutOfRangeException(nameof(count));
            return AppendCrc(new byte[] { slave, 0x03, (byte)(address >> 8), (byte)address, (byte)(count >> 8), (byte)count });
        }

        public static byte[] BuildWriteMultiple(byte slave, ushort address, ushort[] values)
        {
            if (values == null || values.Length < 1 || values.Length > 123) throw new ArgumentOutOfRangeException(nameof(values));
            var f = new byte[7 + values.Length * 2];
            f[0] = slave;
            f[1] = 0x10;
            f[2] = (byte)(address >> 8);
            f[3] = (byte)address;
            f[4] = (byte)(values.Length >> 8);
            f[5] = (byte)values.Length;
            f[6] = (byte)(values.Length * 2);
            for (int i = 0; i < values.Length; i++)
            {
                f[7 + i * 2] = (byte)(values[i] >> 8);
                f[8 + i * 2] = (byte)values[i];
            }
            return AppendCrc(f);
        }

        public static ushort Crc16(byte[] data, int offset, int count)
        {
            ushort crc = 0xFFFF;
            for (int i = offset; i < offset + count; i++)
            {
                crc ^= data[i];
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
            return crc;
        }

        public static byte[] AppendCrc(byte[] frame)
        {
            ushort crc = Crc16(frame, 0, frame.Length);
            var f = new byte[frame.Length + 2];
            Buffer.BlockCopy(frame, 0, f, 0, frame.Length);
            f[frame.Length] = (byte)crc;          // low byte ก่อน
            f[frame.Length + 1] = (byte)(crc >> 8);
            return f;
        }

        public static string Hex(byte[] data) => BitConverter.ToString(data).Replace("-", " ");

        // ---------------- ส่ง / รับ ----------------

        private byte[] Transact(byte[] request, int expectedLength)
        {
            lock (ioLock)
            {
                if (!IsOpen) throw new InvalidOperationException("ยังไม่ได้เปิด COM port ของ board");

                Exception last = null;
                for (int attempt = 0; attempt <= Retries; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(50); // เว้นช่วงเงียบก่อนส่งซ้ำ
                    try
                    {
                        port.DiscardInBuffer();
                        port.Write(request, 0, request.Length);
                        byte[] resp = ReadResponse(request, expectedLength);
                        if (resp != null) return resp;
                        last = new TimeoutException($"board ไม่ตอบ (รอ {TimeoutMs} ms, ส่ง {attempt + 1} ครั้ง)");
                    }
                    catch (BoardException ex) when (ex.Retryable)
                    {
                        last = ex;
                    }
                    catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
                    {
                        // สาย USB หลุด / พอร์ตถูกปิด
                        Close();
                        throw new InvalidOperationException("COM port ของ board ใช้งานไม่ได้: " + ex.Message, ex);
                    }
                }
                throw last ?? new TimeoutException("board ไม่ตอบ");
            }
        }

        /// <returns>เฟรมคำตอบที่ CRC ถูก หรือ null ถ้าหมดเวลา</returns>
        private byte[] ReadResponse(byte[] request, int expectedLength)
        {
            var buf = new byte[512];
            int len = 0;
            var sw = Stopwatch.StartNew();

            while (sw.ElapsedMilliseconds < TimeoutMs)
            {
                int available = port.BytesToRead;
                if (available <= 0)
                {
                    Thread.Sleep(2);
                    continue;
                }

                len += port.Read(buf, len, Math.Min(available, buf.Length - len));
                if (len >= buf.Length) break;

                // ตัวแปลงบางรุ่นส่งเสียงสะท้อน (echo) ของคำสั่งเรากลับมา → ตัดทิ้ง
                if (len >= request.Length && StartsWith(buf, len, request))
                {
                    Buffer.BlockCopy(buf, request.Length, buf, 0, len - request.Length);
                    len -= request.Length;
                }

                if (len >= 5 && buf[0] == request[0] && buf[1] == (request[1] | 0x80))
                {
                    if (Crc16(buf, 0, 3) == (buf[3] | (buf[4] << 8)))
                        throw new BoardException($"board ตอบ Error (exception code {buf[2]}: {ExceptionName(buf[2])})");
                }

                if (len >= expectedLength)
                {
                    var resp = new byte[expectedLength];
                    Buffer.BlockCopy(buf, 0, resp, 0, expectedLength);
                    if (resp[0] != request[0] || resp[1] != request[1])
                        throw new BoardException($"คำตอบไม่ใช่ของคำสั่งนี้ (มีอุปกรณ์อื่นคุยบนสายอยู่?): {Hex(resp)}", retryable: true);
                    ushort crc = Crc16(resp, 0, expectedLength - 2);
                    if (resp[expectedLength - 2] != (byte)crc || resp[expectedLength - 1] != (byte)(crc >> 8))
                        throw new BoardException($"CRC ของคำตอบผิด: {Hex(resp)}", retryable: true);
                    return resp;
                }
            }
            return null;
        }

        private static bool StartsWith(byte[] buf, int len, byte[] prefix)
        {
            if (len < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++) if (buf[i] != prefix[i]) return false;
            return true;
        }

        private static string ExceptionName(byte code)
        {
            switch (code)
            {
                case 1: return "Illegal Function";
                case 2: return "Illegal Data Address";
                case 3: return "Illegal Data Value";
                case 4: return "Slave Device Failure";
                case 6: return "Slave Busy";
                default: return "Unknown";
            }
        }
    }
}
