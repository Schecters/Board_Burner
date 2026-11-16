using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Board_Burner
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Board_Burner.exe --selftest → ตรวจเฟรม/CRC/การแปลง SN เทียบกับค่าที่ดักได้จริง (ไม่ต้องต่ออุปกรณ์)
            if (args.Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
                return SelfTest.Run();

            // Board_Burner.exe --boardcheck → อ่านอย่างเดียว (reg เช็ก + SN) จาก board ด้วยค่าใน board_burner.cfg
            if (args.Any(a => string.Equals(a, "--boardcheck", StringComparison.OrdinalIgnoreCase)))
                return SelfTest.BoardCheck();

            // กันเปิดซ้ำ 2 หน้าต่าง (COM port / PLC จะชนกัน)
            using (var mutex = new Mutex(true, "Board_Burner_SingleInstance", out bool created))
            {
                if (!created)
                {
                    MessageBox.Show("Board Burner เปิดอยู่แล้ว", "Board Burner", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) =>
                    MessageBox.Show(e.Exception.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Application.Run(new MainForm());
                return 0;
            }
        }
    }
}
