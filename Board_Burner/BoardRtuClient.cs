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

        /// <summary>
        /// ข้อมูลที่ "หน้าตาเหมือน echo" แต่ CRC ถูกเป็นคำตอบได้ด้วย (FC10 คำตอบ 6 byte แรกเหมือนคำสั่ง)
        /// → ถ้าสายเงียบนานเท่านี้ถือว่าเป็นคำตอบจริง (มากกว่า latency ของ USB-serial ~16 ms)
        /// </summary>
        private const int EchoSettleMs = 50;

        /// <returns>เฟรมคำตอบที่ CRC ถูก หรือ null ถ้าหมดเวลา</returns>
        private byte[] ReadResponse(byte[] request, int expectedLength)
        {
            var buf = new byte[512];
            int len = 0;
            string badFrame = null;
            var sw = Stopwatch.StartNew();
            long lastByteAt = 0;

            while (true)
            {
                int available = port.BytesToRead;
                if (available > 0)
                {
                    len += port.Read(buf, len, Math.Min(available, buf.Length - len));
                    lastByteAt = sw.ElapsedMilliseconds;
                }

                bool timedOut = sw.ElapsedMilliseconds >= TimeoutMs;
                bool idle = timedOut || sw.ElapsedMilliseconds - lastByteAt >= EchoSettleMs;
                switch (ScanResponse(buf, ref len, request, expectedLength, idle, out byte[] frame, ref badFrame))
                {
                    case ScanResult.Frame:
                        return frame;
                    case ScanResult.ExceptionFrame:
                        throw new BoardException($"board ตอบ Error (exception code {frame[2]}: {ExceptionName(frame[2])})");
                }

                if (timedOut) break;
                if (available <= 0) Thread.Sleep(2);
            }

            if (badFrame != null)
                throw new BoardException($"คำตอบเสีย (CRC ผิด / ไม่ใช่ของคำสั่งนี้): {badFrame}", retryable: true);
            if (len > 0)
            {
                var rest = new byte[len];
                Buffer.BlockCopy(buf, 0, rest, 0, len);
                throw new BoardException($"board ตอบไม่ครบ: {Hex(rest)}", retryable: true);
            }
            return null;
        }

        internal enum ScanResult { NeedMore, Frame, ExceptionFrame }

        /// <summary>
        /// หาเฟรมคำตอบใน buffer (แยกออกมาให้ selftest ทดสอบได้)
        ///  - ตัด echo ของคำสั่งเราทิ้ง — ถ้า echo ยังมาไม่ครบ (byte ทยอยเข้า) รอต่อ
        ///  - byte ขยะนำหน้า (เช่น 00 ตอนสลับทิศทาง RS485) / เฟรม CRC ผิด → เลื่อนทิ้งทีละ byte แล้วหาต่อ
        /// </summary>
        /// <param name="lineIdle">สายเงียบแล้ว — ใช้ตัดสินกรณีข้อมูลเหมือน echo แต่ CRC ถูกเป็นคำตอบ</param>
        /// <param name="badFrame">เฟรมเสียล่าสุดที่ทิ้งไป (ไว้แสดงใน Error)</param>
        internal static ScanResult ScanResponse(byte[] buf, ref int len, byte[] request, int expectedLength,
            bool lineIdle, out byte[] frame, ref string badFrame)
        {
            frame = null;
            byte slave = request[0], fc = request[1];

            while (len > 0)
            {
                int same = 0;
                while (same < len && same < request.Length && buf[same] == request[same]) same++;
                if (same == request.Length)
                {
                    Shift(buf, ref len, request.Length); // echo ครบ → ตัดทิ้ง
                    continue;
                }
                bool maybeEcho = same == len; // ทุก byte ที่มีตรงกับต้นคำสั่ง = อาจเป็น echo ที่ยังมาไม่ครบ

                if (buf[0] != slave) { Shift(buf, ref len, 1); continue; }
                if (len < 2) return ScanResult.NeedMore;

                if (buf[1] == (fc | 0x80))
                {
                    if (len < 5) return ScanResult.NeedMore;
                    if (CrcOk(buf, 5)) { frame = Take(buf, 5); return ScanResult.ExceptionFrame; }
                    badFrame = Hex(Take(buf, 5));
                    Shift(buf, ref len, 1);
                    continue;
                }
                if (buf[1] != fc) { Shift(buf, ref len, 1); continue; }

                if (len < expectedLength) return ScanResult.NeedMore;
                if (CrcOk(buf, expectedLength))
                {
                    if (maybeEcho && !lineIdle) return ScanResult.NeedMore;
                    frame = Take(buf, expectedLength);
                    return ScanResult.Frame;
                }
                if (maybeEcho) return ScanResult.NeedMore;
                badFrame = Hex(Take(buf, expectedLength));
                Shift(buf, ref len, 1);
            }
            return ScanResult.NeedMore;
        }

        private static bool CrcOk(byte[] buf, int length)
        {
            ushort crc = Crc16(buf, 0, length - 2);
            return buf[length - 2] == (byte)crc && buf[length - 1] == (byte)(crc >> 8);
        }

        private static byte[] Take(byte[] buf, int count)
        {
            var r = new byte[count];
            Buffer.BlockCopy(buf, 0, r, 0, count);
            return r;
        }

        private static void Shift(byte[] buf, ref int len, int count)
        {
            Buffer.BlockCopy(buf, count, buf, 0, len - count);
            len -= count;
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
