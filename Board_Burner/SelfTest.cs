using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Board_Burner
{
    /// <summary>
    /// ตรวจโค้ดสร้างเฟรมเทียบกับเฟรมที่ดักได้จากโปรแกรมเดิม / ที่ทดสอบกับ board จริงแล้ว (2026-11-16)
    /// ผลเขียนที่ selftest_result.txt ข้าง .exe, exit code 0 = ผ่านทั้งหมด
    /// </summary>
    internal static class SelfTest
    {
        private static int failed;
        private static readonly StringBuilder output = new StringBuilder();

        public static int Run()
        {
            // อ่าน reg 99 (เช็ก board)
            Expect("read reg 99", BoardRtuClient.BuildReadHolding(1, 99, 1), "01 03 00 63 00 01 74 14");
            Expect("read SN 5 regs", BoardRtuClient.BuildReadHolding(1, 0, 5), "01 03 00 00 00 05 85 C9");

            // ล้าง 17 คำสั่ง: CRC ตามที่ดักได้
            string[] clearCrc =
            {
                "A5 E4", "FF 02", "A8 90", "A9 41", "A9 72", "A8 A3", "A9 14",
                "54 83", "64 0C", "51 EA", "66 EB", "39 A6", "05 B5", "EF AD", "6C 39", "95 B1", "10 6B",
            };
            Check("clear = 17 blocks", BoardOperations.ClearBlocks.Length == 17, BoardOperations.ClearBlocks.Length.ToString());
            for (int i = 0; i < BoardOperations.ClearBlocks.Length; i++)
            {
                var (start, count) = BoardOperations.ClearBlocks[i];
                byte[] f = BoardRtuClient.BuildWriteMultiple(1, start, new ushort[count]);
                string tail = BoardRtuClient.Hex(f.Skip(f.Length - 2).ToArray());
                Check($"clear #{i + 1} reg {start}+{count} CRC", tail == clearCrc[i], $"{tail} (ต้องเป็น {clearCrc[i]})");
            }

            // SN (สลับ byte)
            Expect("SN ABC12345 (5 regs)",
                BoardRtuClient.BuildWriteMultiple(1, 0, BoardOperations.EncodeSn("ABC12345", 5, true)),
                "01 10 00 00 00 05 0A 42 41 31 43 33 32 35 34 00 00 5C AC");
            Expect("SN 111111 (5 regs) = ที่โปรแกรมเดิมส่ง",
                BoardRtuClient.BuildWriteMultiple(1, 0, BoardOperations.EncodeSn("111111", 5, true)),
                "01 10 00 00 00 05 0A 31 31 31 31 31 31 00 00 00 00 92 AD");
            byte[] longSn = BoardRtuClient.BuildWriteMultiple(1, 0, BoardOperations.EncodeSn("AFB0612LBA02A026B392138 Y", 32, true));
            Expect("SN 25 ตัว (32 regs) หัวเฟรม", longSn.Take(33).ToArray(),
                "01 10 00 00 00 20 40 46 41 30 42 31 36 4C 32 41 42 32 30 30 41 36 32 33 42 32 39 33 31 20 38 00 59");
            Check("SN 25 ตัว CRC", BoardRtuClient.Hex(longSn.Skip(longSn.Length - 2).ToArray()) == "FF 0A",
                BoardRtuClient.Hex(longSn.Skip(longSn.Length - 2).ToArray()));

            // ถอด SN: ข้อมูลจริงจาก log ของโปรแกรมเดิม
            Check("decode '12458'", BoardOperations.DecodeSn(Regs("32 31 35 34 00 38 00 00 00 00"), true) == "12458", null);
            Check("decode '11111'", BoardOperations.DecodeSn(Regs("31 31 31 31 00 31 00 00 00 00"), true) == "11111", null);
            foreach (string sn in new[] { "A", "AB", "ABC12345", "AFB0612LBA02A026B392138 Y", new string('Z', 64) })
                Check($"encode/decode '{sn}'", BoardOperations.DecodeSn(BoardOperations.EncodeSn(sn, 32, true), true) == sn, null);

            // ตรวจ SN
            Check("validate ERROR", BoardOperations.ValidateSn("ERROR", 64) != null, null);
            Check("validate ยาวเกิน", BoardOperations.ValidateSn(new string('A', 65), 64) != null, null);
            Check("validate ภาษาไทย", BoardOperations.ValidateSn("ก1", 64) != null, null);
            Check("validate ปกติ", BoardOperations.ValidateSn("AFB0612LBA02A026B392138 Y", 64) == null, null);

            // Address PLC
            CheckAddr("M3031", 3031, PlcArea.Coil);
            CheckAddr("M3030", 3030, PlcArea.Coil);
            CheckAddr("D100", 100, PlcArea.Register);
            CheckAddr("Y0.1", 40961, PlcArea.Coil);
            CheckAddr("X1.0", 24592, PlcArea.InputBit);
            Check("address ผิด", !PlcClient.TryParseAddress("Q12", out _, out _), null);

            // แยกคำตอบ RTU: echo / byte ขยะ / byte ทยอยเข้า
            byte[] rq99 = BoardRtuClient.BuildReadHolding(1, 99, 1);
            byte[] rs99 = Bytes("01 03 02 01 07 F8 16");
            byte[] rqSn = BoardRtuClient.BuildWriteMultiple(1, 0, BoardOperations.EncodeSn("AFB0612LBA02A026B392138 Y", 32, true));
            byte[] rsSn = BoardRtuClient.AppendCrc(rqSn.Take(6).ToArray());
            byte[] exc = BoardRtuClient.AppendCrc(new byte[] { 1, 0x90, 2 });
            foreach (int chunk in new[] { 1, 3, 7, 200 })
            {
                CheckScan($"FC03 ไม่มี echo (ทีละ {chunk})", rq99, 7, rs99, chunk, BoardRtuClient.ScanResult.Frame, rs99);
                CheckScan($"FC03 + echo (ทีละ {chunk})", rq99, 7, rq99.Concat(rs99).ToArray(), chunk, BoardRtuClient.ScanResult.Frame, rs99);
                CheckScan($"FC03 + ขยะ 00 นำหน้า (ทีละ {chunk})", rq99, 7, new byte[] { 0, 0xFF }.Concat(rs99).ToArray(), chunk, BoardRtuClient.ScanResult.Frame, rs99);
                CheckScan($"FC10 ไม่มี echo (ทีละ {chunk})", rqSn, 8, rsSn, chunk, BoardRtuClient.ScanResult.Frame, rsSn);
                CheckScan($"FC10 + echo (ทีละ {chunk})", rqSn, 8, rqSn.Concat(rsSn).ToArray(), chunk, BoardRtuClient.ScanResult.Frame, rsSn);
                CheckScan($"FC10 + echo + ขยะ (ทีละ {chunk})", rqSn, 8, new byte[] { 0 }.Concat(rqSn).Concat(new byte[] { 0 }).Concat(rsSn).ToArray(), chunk, BoardRtuClient.ScanResult.Frame, rsSn);
                CheckScan($"FC10 exception + echo (ทีละ {chunk})", rqSn, 8, rqSn.Concat(exc).ToArray(), chunk, BoardRtuClient.ScanResult.ExceptionFrame, exc);
            }
            byte[] badCrc = (byte[])rs99.Clone();
            badCrc[6] ^= 0xFF;
            CheckScan("FC03 CRC ผิด → ไม่รับ", rq99, 7, badCrc, 200, BoardRtuClient.ScanResult.NeedMore, null);
            CheckScan("FC10 echo มาครึ่งเดียว → รอ", rqSn, 8, rqSn.Take(30).ToArray(), 200, BoardRtuClient.ScanResult.NeedMore, null);

            // SnInbox: SN มาก่อน Trigger / ซ้ำชิ้นก่อน
            var inbox = new SnInbox();
            Check("inbox: มาก่อน Arm → เก็บ", inbox.Post("SN1") == SnPostResult.Stored, null);
            Check("inbox: Arm ใช้ SN ที่มาก่อน", inbox.Arm(2000).Sn == "SN1", null);
            Check("inbox: ได้แล้วรับซ้ำไม่ได้", inbox.Post("SN2") == SnPostResult.Ignored, null);
            inbox.Disarm();
            Check("inbox: สแกนชิ้นเดิมซ้ำหลังจบ → ไม่ใช้", inbox.Post("SN1") == SnPostResult.Ignored, null);
            inbox.Post("SN3");
            Check("inbox: ปิดรับ SN มาก่อน (0 ms) → ไม่ใช้", inbox.Arm(0).Sn == null, null);
            Check("inbox: Arm แล้วรับ SN ใหม่", inbox.Post("SN4") == SnPostResult.Taken, null);
            inbox.Disarm();

            // ค่าตั้ง: Save → Load ต้องได้ค่าเดิม
            string tmp = Path.Combine(Path.GetTempPath(), "board_burner_selftest.cfg");
            var s = new AppSettings { PlcIp = "10.1.2.3", TriggerAddress = "M100", ResultOkValue = 7, BurnResultAddress = "D300", Parity = System.IO.Ports.Parity.Odd, SnSwapBytes = false, CheckExpectedValue = "" };
            s.Save(tmp);
            AppSettings l = AppSettings.Load(tmp);
            File.Delete(tmp);
            Check("settings round-trip", l.PlcIp == "10.1.2.3" && l.TriggerAddress == "M100" && l.ResultOkValue == 7 && l.BurnResultAddress == "D300"
                && l.Parity == System.IO.Ports.Parity.Odd && !l.SnSwapBytes && l.CheckExpectedValue == "", null);
            Check("default settings valid", new AppSettings().Validate() == null, new AppSettings().Validate());

            output.AppendLine(failed == 0 ? "ALL PASS" : $"FAILED: {failed}");
            File.WriteAllText(Path.Combine(Application.StartupPath, "selftest_result.txt"), output.ToString(), new UTF8Encoding(true));
            return failed == 0 ? 0 : 1;
        }

        /// <summary>อ่านอย่างเดียวจาก board จริง (ไม่เขียน ไม่ล้าง) ผลเขียนที่ boardcheck_result.txt</summary>
        public static int BoardCheck()
        {
            AppSettings s = AppSettings.Load();
            var sb = new StringBuilder();
            int code = 0;
            using (var rtu = new BoardRtuClient())
            {
                var ops = new BoardOperations(rtu, () => s);
                try
                {
                    ops.EnsureOpen();
                    sb.AppendLine($"เปิด {s.ComPort} {s.BaudRate} {s.Parity} {s.DataBits} {s.StopBits} slave {s.BoardSlaveId}");
                    ushort v = ops.CheckConnectionAsync().GetAwaiter().GetResult();
                    sb.AppendLine($"PASS  register {s.CheckRegister} = {v}");
                    string sn = ops.ReadSnAsync().GetAwaiter().GetResult();
                    sb.AppendLine($"PASS  SN บน board = \"{sn}\" ({sn.Length} ตัว)");
                }
                catch (Exception ex)
                {
                    code = 1;
                    sb.AppendLine("FAIL  " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            File.WriteAllText(Path.Combine(Application.StartupPath, "boardcheck_result.txt"), sb.ToString(), new UTF8Encoding(true));
            return code;
        }

        private static ushort[] Regs(string hex)
        {
            byte[] b = hex.Split(' ').Select(x => Convert.ToByte(x, 16)).ToArray();
            return Enumerable.Range(0, b.Length / 2).Select(i => (ushort)((b[i * 2] << 8) | b[i * 2 + 1])).ToArray();
        }

        private static byte[] Bytes(string hex) => hex.Split(' ').Select(x => Convert.ToByte(x, 16)).ToArray();

        /// <summary>ป้อน byte ทีละ chunk เหมือนอ่านจาก COM (สายยังไม่เงียบ) แล้วสุดท้ายถือว่าสายเงียบ</summary>
        private static void CheckScan(string name, byte[] request, int expectedLength, byte[] stream, int chunk,
            BoardRtuClient.ScanResult want, byte[] wantFrame)
        {
            var buf = new byte[512];
            int len = 0, pos = 0;
            string bad = null;
            BoardRtuClient.ScanResult r = BoardRtuClient.ScanResult.NeedMore;
            byte[] frame = null;
            while (pos < stream.Length && r == BoardRtuClient.ScanResult.NeedMore)
            {
                int n = Math.Min(chunk, stream.Length - pos);
                Buffer.BlockCopy(stream, pos, buf, len, n);
                pos += n;
                len += n;
                r = BoardRtuClient.ScanResponse(buf, ref len, request, expectedLength, false, out frame, ref bad);
            }
            if (r == BoardRtuClient.ScanResult.NeedMore)
                r = BoardRtuClient.ScanResponse(buf, ref len, request, expectedLength, true, out frame, ref bad);
            bool ok = r == want && (wantFrame == null || (frame != null && frame.SequenceEqual(wantFrame)));
            Check("scan: " + name, ok, $"{r} {(frame == null ? "" : BoardRtuClient.Hex(frame))}");
        }

        private static void Expect(string name, byte[] actual, string expectedHex)
        {
            string a = BoardRtuClient.Hex(actual);
            Check(name, a == expectedHex, a == expectedHex ? null : $"ได้ {a}\n         ต้องเป็น {expectedHex}");
        }

        private static void CheckAddr(string text, ushort addr, PlcArea area)
        {
            bool ok = PlcClient.TryParseAddress(text, out ushort a, out PlcArea t) && a == addr && t == area;
            Check($"address {text}", ok, $"{a} {t}");
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (!ok) failed++;
            output.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}" + (!ok && detail != null ? "  → " + detail : ""));
        }
    }
}
