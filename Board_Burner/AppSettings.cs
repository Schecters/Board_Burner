using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

namespace Board_Burner
{
    /// <summary>
    /// ค่าตั้งทั้งหมดของโปรแกรม แก้ได้ใน Tab Settings (PropertyGrid) และเก็บในไฟล์ board_burner.cfg (key=value) ข้าง .exe
    /// </summary>
    public sealed class AppSettings
    {
        public static readonly string FilePath = Path.Combine(Application.StartupPath, "board_burner.cfg");

        // ---------------- PLC ----------------
        [Category("1. PLC"), DisplayName("IP"), Description("IP ของ PLC (Modbus TCP)")]
        public string PlcIp { get; set; } = "192.168.1.30";

        [Category("1. PLC"), DisplayName("Port"), Description("Port Modbus TCP ของ PLC (ปกติ 502)")]
        public int PlcPort { get; set; } = 502;

        [Category("1. PLC"), DisplayName("Slave ID"), Description("Slave / Unit ID ของ PLC")]
        public int PlcSlaveId { get; set; } = 1;

        [Category("1. PLC"), DisplayName("Poll (ms)"), Description("อ่านสัญญาณ Trigger ทุกกี่ ms")]
        public int PlcPollMs { get; set; } = 100;

        // ---------------- PLC Address ----------------
        [Category("2. PLC Address"), DisplayName("Trigger (เริ่มงาน)"), Description("PLC แจ้งว่าชิ้นงานพร้อม = 1 → เริ่ม Burn (รูปแบบ M/D/X/Y เช่น M3031)")]
        public string TriggerAddress { get; set; } = "M3031";

        [Category("2. PLC Address"), DisplayName("Result (ผลเช็ก board)"), Description("เขียนผล: ค่า OK เมื่อเช็ก board ผ่าน / ค่า Error เมื่อผิดพลาด (เช่น D100)")]
        public string ResultAddress { get; set; } = "D100";

        [Category("2. PLC Address"), DisplayName("Done (เสร็จ / ปล่อยชิ้นงาน)"), Description("เขียน 1 เมื่อจบงาน ทั้งกรณีสำเร็จและผิดพลาด (เช่น M3030) — PLC เป็นคนเคลียร์")]
        public string DoneAddress { get; set; } = "M3030";

        [Category("2. PLC Address"), DisplayName("Result: ค่า OK"), Description("ค่าที่เขียนลง Result เมื่อ board ตอบปกติ")]
        public int ResultOkValue { get; set; } = 1;

        [Category("2. PLC Address"), DisplayName("Result: ค่า Error"), Description("ค่าที่เขียนลง Result เมื่อผิดพลาด (board ไม่ตอบ / ไม่ได้ SN / Burn ไม่ผ่าน)")]
        public int ResultErrorValue { get; set; } = 2;

        [Category("2. PLC Address"), DisplayName("Burn Result (ผล Burn)"), Description("เขียนผลตอนจบชิ้น: ค่า OK เมื่อ Burn SN ผ่าน / ค่า Error เมื่อ Burn ไม่ได้ (ผิดพลาดขั้นไหนก็ได้) (เช่น D200)")]
        public string BurnResultAddress { get; set; } = "D200";

        [Category("2. PLC Address"), DisplayName("Burn Result: ค่า OK"), Description("ค่าที่เขียนลง Burn Result เมื่อ Burn SN ผ่าน")]
        public int BurnResultOkValue { get; set; } = 1;

        [Category("2. PLC Address"), DisplayName("Burn Result: ค่า Error"), Description("ค่าที่เขียนลง Burn Result เมื่อ Burn ไม่ได้")]
        public int BurnResultErrorValue { get; set; } = 2;

        // ---------------- Board COM ----------------
        [Category("3. Board COM (RS485)"), DisplayName("COM Port"), Description("พอร์ตของตัวแปลง RS232/RS485")]
        [TypeConverter(typeof(ComPortConverter))]
        public string ComPort { get; set; } = "COM8";

        [Category("3. Board COM (RS485)"), DisplayName("Baud rate")]
        public int BaudRate { get; set; } = 9600;

        [Category("3. Board COM (RS485)"), DisplayName("Parity"), Description("board นี้ต้องใช้ Even (8N1 จะไม่ตอบ)")]
        public Parity Parity { get; set; } = Parity.Even;

        [Category("3. Board COM (RS485)"), DisplayName("Data bits")]
        public int DataBits { get; set; } = 8;

        [Category("3. Board COM (RS485)"), DisplayName("Stop bits")]
        public StopBits StopBits { get; set; } = StopBits.One;

        [Category("3. Board COM (RS485)"), DisplayName("Slave ID ของ board")]
        public int BoardSlaveId { get; set; } = 1;

        [Category("3. Board COM (RS485)"), DisplayName("รอคำตอบ (ms)"), Description("รอ board ตอบต่อ 1 คำสั่ง")]
        public int BoardTimeoutMs { get; set; } = 1000;

        [Category("3. Board COM (RS485)"), DisplayName("ส่งซ้ำ (ครั้ง)"), Description("board ไม่ตอบ → ส่งซ้ำกี่ครั้งก่อนถือว่าผิดพลาด")]
        public int BoardRetries { get; set; } = 2;

        [Category("3. Board COM (RS485)"), DisplayName("เช็ก: Register"), Description("register ที่อ่านเพื่อเช็กว่าต่อ board ได้ (โปรแกรมเดิมใช้ 99)")]
        public int CheckRegister { get; set; } = 99;

        [Category("3. Board COM (RS485)"), DisplayName("เช็ก: ค่าที่ต้องได้"), Description("ค่าที่ register เช็กต้องเป็น (263) — เว้นว่าง = แค่ board ตอบก็ผ่าน")]
        public string CheckExpectedValue { get; set; } = "263";

        // ---------------- SN ----------------
        [Category("4. Serial Number"), DisplayName("Register เริ่ม")]
        public int SnStartRegister { get; set; } = 0;

        [Category("4. Serial Number"), DisplayName("จำนวน Register"), Description("32 register = 64 ตัวอักษร (ส่วนที่เหลือเติม 0)")]
        public int SnRegisterCount { get; set; } = 32;

        [Category("4. Serial Number"), DisplayName("สลับ byte"), Description("board เก็บ 2 ตัวอักษรต่อ register แบบสลับ byte (\"AB\" ส่งเป็น 42 41) — ต้องเปิดไว้")]
        public bool SnSwapBytes { get; set; } = true;

        [Category("4. Serial Number"), DisplayName("ความยาวสูงสุด"), Description("SN ยาวเกินนี้ = Error (ต้องไม่เกิน จำนวน Register × 2)")]
        public int SnMaxLength { get; set; } = 64;

        [Category("4. Serial Number"), DisplayName("อ่านกลับตรวจ"), Description("เขียนเสร็จแล้วอ่านกลับมาเทียบว่าตรงกัน")]
        public bool VerifyAfterWrite { get; set; } = true;

        // ---------------- Keyence ----------------
        [Category("5. Keyence"), DisplayName("IP")]
        public string KeyenceIp { get; set; } = "192.168.1.99";

        [Category("5. Keyence"), DisplayName("Port"), Description("Data port ของ Keyence (9004) หรือ relay port ของ MES Bridge (เช่น 9005)")]
        public int KeyencePort { get; set; } = 9004;

        [Category("5. Keyence"), DisplayName("รอ SN (วินาที)"), Description("หลังล้าง board แล้วรอ SN จาก Keyence นานสุดกี่วินาที")]
        public int SnWaitSeconds { get; set; } = 10;

        [Category("5. Keyence"), DisplayName("รับ SN ที่มาก่อน Trigger (ms)"), Description("Keyence สแกนเสร็จก่อนโปรแกรมเห็น Trigger → ยังใช้ SN นั้นได้ถ้ามาก่อน Trigger ไม่เกินเท่านี้ (0 = ไม่รับ) — SN ซ้ำกับชิ้นก่อนจะไม่ถูกใช้")]
        public int SnEarlyAcceptMs { get; set; } = 2000;

        // ---------------- Auto ----------------
        [Category("6. Auto / อื่น ๆ"), DisplayName("ต่ออุปกรณ์เองตอนเปิดโปรแกรม"), Description("เปิดโปรแกรมแล้วต่อ PLC / COM / Keyence ให้เอง และต่อใหม่เองเมื่อหลุด")]
        public bool AutoConnectOnStartup { get; set; } = true;

        [Category("6. Auto / อื่น ๆ"), DisplayName("เริ่ม Auto ต่อจากครั้งก่อน"), Description("ถ้าตอนปิดโปรแกรม Auto ทำงานอยู่ เปิดใหม่แล้วเริ่ม Auto ให้เอง")]
        public bool ResumeAutoOnStartup { get; set; } = false;

        [Category("6. Auto / อื่น ๆ"), DisplayName("โฟลเดอร์ Log")]
        public string LogFolder { get; set; } = @"D:\Board_Burner\logs";

        /// <summary>สถานะ Auto ล่าสุด (โปรแกรมจำเอง ไม่แสดงในหน้าตั้งค่า)</summary>
        [Browsable(false)]
        public bool LastAutoRunning { get; set; } = false;

        // =====================================================================

        public AppSettings Clone()
        {
            var copy = new AppSettings();
            foreach (PropertyInfo p in Props()) p.SetValue(copy, p.GetValue(this));
            return copy;
        }

        /// <summary>คืนข้อความ Error ถ้าค่าใดไม่ถูกต้อง (null = ผ่าน)</summary>
        public string Validate()
        {
            var errors = new List<string>();
            if (!PlcClient.TryParseAddress(TriggerAddress, out _, out _)) errors.Add($"Trigger address '{TriggerAddress}' ไม่ถูกต้อง");
            if (!PlcClient.TryParseAddress(ResultAddress, out _, out var rt) || rt == PlcArea.InputBit) errors.Add($"Result address '{ResultAddress}' ไม่ถูกต้อง (ต้องเป็น D หรือ M/Y)");
            if (!PlcClient.TryParseAddress(BurnResultAddress, out _, out var bt) || bt == PlcArea.InputBit) errors.Add($"Burn Result address '{BurnResultAddress}' ไม่ถูกต้อง (ต้องเป็น D หรือ M/Y)");
            if (!PlcClient.TryParseAddress(DoneAddress, out _, out var dt) || dt == PlcArea.InputBit) errors.Add($"Done address '{DoneAddress}' ไม่ถูกต้อง (ต้องเป็น M/Y หรือ D)");
            if (PlcPort <= 0 || PlcPort > 65535) errors.Add("PLC Port ต้องอยู่ระหว่าง 1-65535");
            if (KeyencePort <= 0 || KeyencePort > 65535) errors.Add("Keyence Port ต้องอยู่ระหว่าง 1-65535");
            if (PlcSlaveId < 0 || PlcSlaveId > 255) errors.Add("PLC Slave ID ต้องอยู่ระหว่าง 0-255");
            if (BoardSlaveId < 1 || BoardSlaveId > 247) errors.Add("Slave ID ของ board ต้องอยู่ระหว่าง 1-247");
            if (PlcPollMs < 20) errors.Add("Poll ต้องไม่น้อยกว่า 20 ms");
            if (BoardTimeoutMs < 50) errors.Add("รอคำตอบ board ต้องไม่น้อยกว่า 50 ms");
            if (BoardRetries < 0 || BoardRetries > 10) errors.Add("ส่งซ้ำต้องอยู่ระหว่าง 0-10");
            if (SnRegisterCount < 1 || SnRegisterCount > 123) errors.Add("จำนวน Register ของ SN ต้องอยู่ระหว่าง 1-123");
            if (SnMaxLength < 1 || SnMaxLength > SnRegisterCount * 2) errors.Add($"ความยาว SN สูงสุดต้องอยู่ระหว่าง 1-{SnRegisterCount * 2}");
            if (SnStartRegister < 0 || SnStartRegister + SnRegisterCount > 65536) errors.Add("Register เริ่มของ SN ไม่ถูกต้อง");
            if (CheckRegister < 0 || CheckRegister > 65535) errors.Add("Register เช็ก board ต้องอยู่ระหว่าง 0-65535");
            if (!string.IsNullOrWhiteSpace(CheckExpectedValue) && !ushort.TryParse(CheckExpectedValue.Trim(), out _))
                errors.Add("ค่าที่ต้องได้จากการเช็ก board ต้องเป็นตัวเลข 0-65535 หรือเว้นว่าง");
            if (SnWaitSeconds < 1) errors.Add("รอ SN ต้องไม่น้อยกว่า 1 วินาที");
            if (SnEarlyAcceptMs < 0 || SnEarlyAcceptMs > 60000) errors.Add("รับ SN ที่มาก่อน Trigger ต้องอยู่ระหว่าง 0-60000 ms");
            if (string.IsNullOrWhiteSpace(ComPort)) errors.Add("ยังไม่ได้เลือก COM Port");
            return errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        }

        // ---------------- Load / Save (key=value) ----------------

        public static AppSettings Load(string path = null)
        {
            path = path ?? FilePath;
            var s = new AppSettings();
            if (!File.Exists(path)) return s;

            var props = Props().ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                if (!props.TryGetValue(key, out PropertyInfo p)) continue;
                try { p.SetValue(s, ConvertFrom(p.PropertyType, value)); }
                catch { /* ค่าเสีย → ใช้ default ของช่องนั้น */ }
            }
            return s;
        }

        public void Save(string path = null)
        {
            path = path ?? FilePath;
            var sb = new StringBuilder();
            sb.AppendLine("# Board_Burner settings — แก้ในโปรแกรม (Tab Settings) ได้");
            foreach (PropertyInfo p in Props())
                sb.Append(p.Name).Append('=').AppendLine(ConvertTo(p.GetValue(this)));
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static IEnumerable<PropertyInfo> Props() =>
            typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite);

        private static object ConvertFrom(Type t, string v)
        {
            if (t == typeof(string)) return v;
            if (t == typeof(int)) return int.Parse(v, CultureInfo.InvariantCulture);
            if (t == typeof(bool)) return bool.Parse(v);
            if (t.IsEnum) return Enum.Parse(t, v, true);
            throw new NotSupportedException(t.Name);
        }

        private static string ConvertTo(object v)
        {
            if (v == null) return "";
            if (v is IFormattable f) return f.ToString(null, CultureInfo.InvariantCulture);
            return v.ToString();
        }
    }

    /// <summary>Dropdown รายชื่อ COM port ในเครื่อง (พิมพ์ชื่ออื่นเองได้)</summary>
    public sealed class ComPortConverter : StringConverter
    {
        public override bool GetStandardValuesSupported(ITypeDescriptorContext context) => true;
        public override bool GetStandardValuesExclusive(ITypeDescriptorContext context) => false;
        public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext context)
        {
            string[] ports;
            try { ports = SerialPort.GetPortNames(); } catch { ports = new string[0]; }
            return new StandardValuesCollection(ports.Distinct().OrderBy(p => p.Length).ThenBy(p => p).ToArray());
        }
    }
}
