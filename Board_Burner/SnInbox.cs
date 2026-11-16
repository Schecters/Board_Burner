using System;
using System.Threading;
using System.Threading.Tasks;

namespace Board_Burner
{
    /// <summary>
    /// รับ SN จาก Keyence เฉพาะช่วงที่ "เปิดรับ" (ตั้งแต่ Trigger ของชิ้นนั้นจนจบ) — SN ที่มาก่อน / หลังจากนั้นถูกทิ้ง
    /// เก็บ SN แรกที่มาในรอบนั้น
    /// </summary>
    public sealed class SnInbox
    {
        private readonly object sync = new object();
        private TaskCompletionSource<string> pending;

        public void Arm()
        {
            lock (sync) pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Disarm()
        {
            lock (sync) pending = null;
        }

        /// <returns>true = รับไว้เป็น SN ของชิ้นนี้</returns>
        public bool Post(string sn)
        {
            lock (sync)
            {
                return pending != null && pending.TrySetResult(sn);
            }
        }

        /// <returns>SN หรือ null ถ้าหมดเวลา</returns>
        public async Task<string> WaitAsync(TimeSpan timeout, CancellationToken ct)
        {
            Task<string> task;
            lock (sync)
            {
                if (pending == null) throw new InvalidOperationException("ยังไม่ได้เปิดรับ SN");
                task = pending.Task;
            }
            Task done = await Task.WhenAny(task, Task.Delay(timeout, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return done == task ? task.Result : null;
        }
    }
}
