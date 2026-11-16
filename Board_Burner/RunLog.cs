using System;
using System.IO;
using System.Text;

namespace Board_Burner
{
    /// <summary>
    /// Log ลงไฟล์:
    ///   yyyy-MM-dd.csv        ผลแต่ละชิ้น (เวลา, SN, ผล, สาเหตุ, ใช้เวลา ms)
    ///   events_yyyy-MM-dd.log ข้อความทั้งหมดที่ขึ้นบนหน้าจอ
    /// </summary>
    public static class RunLog
    {
        private static readonly object sync = new object();
        private static readonly Encoding Utf8Bom = new UTF8Encoding(true); // Excel เปิดภาษาไทยได้

        public static void AppendResult(string folder, string sn, bool ok, string reason, long elapsedMs)
        {
            try
            {
                lock (sync)
                {
                    Directory.CreateDirectory(folder);
                    string path = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd") + ".csv");
                    bool isNew = !File.Exists(path);
                    using (var w = new StreamWriter(path, true, Utf8Bom))
                    {
                        if (isNew) w.WriteLine("Time,SN,Result,Reason,ElapsedMs");
                        w.WriteLine(string.Join(",",
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                            Csv(sn), ok ? "OK" : "ERROR", Csv(reason), elapsedMs));
                    }
                }
            }
            catch { /* Log เสียต้องไม่ทำให้ไลน์หยุด */ }
        }

        public static void AppendEvent(string folder, string line)
        {
            try
            {
                lock (sync)
                {
                    Directory.CreateDirectory(folder);
                    string path = Path.Combine(folder, "events_" + DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                    File.AppendAllText(path, line + Environment.NewLine, Utf8Bom);
                }
            }
            catch { }
        }

        private static string Csv(string s)
        {
            s = s ?? "";
            return "\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
        }
    }
}
