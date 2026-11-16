using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Board_Burner
{
    /// <summary>
    /// คำสั่งของ board (ได้จากการดักโปรแกรมเดิม 2026-11-16 — ดู CLAUDE.md)
    /// </summary>
    public sealed class BoardOperations
    {
        /// <summary>
        /// ล้างข้อมูล = เขียน 0 ทับ 17 ช่วง ตามลำดับเดียวกับโปรแกรมเดิม (ช่วงละไม่เกิน 50 register)
        /// </summary>
        public static readonly (ushort Start, ushort Count)[] ClearBlocks =
        {
            (0, 32),
            (100, 15),
            (64, 1), (65, 1), (66, 1), (67, 1), (68, 1),
            (150, 50), (200, 50), (250, 50), (300, 50), (350, 50),
            (400, 50), (450, 50), (500, 50), (550, 50), (600, 50),
        };

        private readonly BoardRtuClient rtu;
        private readonly Func<AppSettings> settings;

        public BoardOperations(BoardRtuClient rtu, Func<AppSettings> settings)
        {
            this.rtu = rtu;
            this.settings = settings;
        }

        /// <summary>ใช้ค่าตั้งล่าสุด (slave / timeout / retry) และเปิด COM port ถ้ายังไม่เปิด</summary>
        public void EnsureOpen()
        {
            AppSettings s = settings();
            rtu.SlaveId = (byte)s.BoardSlaveId;
            rtu.TimeoutMs = s.BoardTimeoutMs;
            rtu.Retries = s.BoardRetries;
            if (rtu.IsOpen && string.Equals(rtu.PortName, s.ComPort, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                rtu.Open(s.ComPort, s.BaudRate, s.Parity, s.DataBits, s.StopBits);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"เปิด {s.ComPort} ไม่ได้ (ถูกโปรแกรมอื่นใช้อยู่ / ไม่มีพอร์ตนี้): {ex.Message}", ex);
            }
        }

        /// <summary>อ่าน register เช็ก (99) แล้วเทียบกับค่าที่ต้องได้ (263)</summary>
        public async Task<ushort> CheckConnectionAsync()
        {
            AppSettings s = settings();
            ushort value = (await rtu.ReadHoldingAsync((ushort)s.CheckRegister, 1).ConfigureAwait(false))[0];
            string expected = (s.CheckExpectedValue ?? "").Trim();
            if (expected.Length > 0 && ushort.TryParse(expected, out ushort want) && value != want)
                throw new BoardException($"board ตอบแต่ค่า register {s.CheckRegister} = {value} ไม่ใช่ {want} (board ผิดรุ่น?)");
            return value;
        }

        public async Task ClearAsync(Action<string> progress = null, CancellationToken ct = default(CancellationToken))
        {
            for (int i = 0; i < ClearBlocks.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (start, count) = ClearBlocks[i];
                progress?.Invoke($"ล้าง {i + 1}/{ClearBlocks.Length}: register {start}-{start + count - 1}");
                try
                {
                    await rtu.WriteMultipleAsync(start, new ushort[count]).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    throw new BoardException($"ล้างคำสั่งที่ {i + 1}/{ClearBlocks.Length} (register {start}-{start + count - 1}) ไม่สำเร็จ: {ex.Message}");
                }
            }
        }

        public async Task WriteSnAsync(string sn)
        {
            AppSettings s = settings();
            string error = ValidateSn(sn, s.SnMaxLength);
            if (error != null) throw new BoardException(error);
            ushort[] regs = EncodeSn(sn, s.SnRegisterCount, s.SnSwapBytes);
            await rtu.WriteMultipleAsync((ushort)s.SnStartRegister, regs).ConfigureAwait(false);
        }

        public async Task<string> ReadSnAsync()
        {
            AppSettings s = settings();
            ushort[] regs = await rtu.ReadHoldingAsync((ushort)s.SnStartRegister, (ushort)s.SnRegisterCount).ConfigureAwait(false);
            return DecodeSn(regs, s.SnSwapBytes);
        }

        // ---------------- แปลง SN ----------------

        /// <summary>null = ใช้ได้, อื่น ๆ = ข้อความ Error</summary>
        public static string ValidateSn(string sn, int maxLength)
        {
            if (string.IsNullOrEmpty(sn)) return "SN ว่าง";
            if (string.Equals(sn.Trim(), "ERROR", StringComparison.OrdinalIgnoreCase)) return "Keyence อ่าน QR ไม่ได้ (ERROR)";
            if (sn.Length > maxLength) return $"SN ยาว {sn.Length} ตัว เกิน {maxLength} ตัว";
            foreach (char c in sn)
                if (c < 0x20 || c > 0x7E) return $"SN มีตัวอักษรที่ไม่ใช่ ASCII ('{c}')";
            return null;
        }

        /// <summary>
        /// ASCII เติม 0 ให้ครบ registerCount × 2 byte
        /// swap = true: register ละ 2 ตัวอักษรแบบสลับ byte ("AB" → 0x4241 ส่งเป็น 42 41) ตามที่ board ต้องการ
        /// </summary>
        public static ushort[] EncodeSn(string sn, int registerCount, bool swap)
        {
            byte[] bytes = new byte[registerCount * 2];
            byte[] ascii = Encoding.ASCII.GetBytes(sn ?? "");
            if (ascii.Length > bytes.Length) throw new ArgumentException("SN ยาวเกินจำนวน register");
            Buffer.BlockCopy(ascii, 0, bytes, 0, ascii.Length);

            var regs = new ushort[registerCount];
            for (int i = 0; i < registerCount; i++)
            {
                byte first = bytes[i * 2], second = bytes[i * 2 + 1];
                regs[i] = swap ? (ushort)((second << 8) | first) : (ushort)((first << 8) | second);
            }
            return regs;
        }

        public static string DecodeSn(ushort[] regs, bool swap)
        {
            var sb = new StringBuilder(regs.Length * 2);
            foreach (ushort r in regs)
            {
                byte hi = (byte)(r >> 8), lo = (byte)r;
                char first = (char)(swap ? lo : hi), second = (char)(swap ? hi : lo);
                if (first != '\0') sb.Append(first);
                if (second != '\0') sb.Append(second);
            }
            return sb.ToString();
        }
    }
}
