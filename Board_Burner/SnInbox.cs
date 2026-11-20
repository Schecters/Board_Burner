using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Board_Burner
{
    public enum SnPostResult
    {
        /// <summary>ใช้เป็น SN ของชิ้นที่กำลังทำ</summary>
        Taken,
        /// <summary>ยังไม่มีชิ้นที่รอ SN → เก็บไว้ ถ้า Trigger มาเร็ว ๆ นี้จะใช้กับชิ้นนั้น</summary>
        Stored,
        /// <summary>ชิ้นนี้ได้ SN ไปแล้ว / SN ซ้ำกับชิ้นก่อน → ไม่ใช้</summary>
        Ignored,
    }

    /// <summary>
    /// รับ SN จาก Keyence ของแต่ละชิ้น:
    ///   - ระหว่างเปิดรับ (Arm → Disarm) ใช้ SN แรกที่มา
    ///   - SN ที่มาตอนยังไม่เปิดรับ เก็บไว้ 1 ค่า — Arm ภายในเวลาที่กำหนดจะใช้ค่านั้น
    ///     (Keyence สแกนเสร็จก่อนโปรแกรมอ่านเจอ Trigger) แต่ถ้าซ้ำกับ SN ชิ้นก่อนจะไม่ใช้ (สแกนซ้ำชิ้นเดิม)
    /// </summary>
    public sealed class SnInbox
    {
        private readonly object sync = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private TaskCompletionSource<string> pending;
        private string earlySn;
        private long earlyAt;
        private string lastTakenSn;

        /// <summary>เปิดรับ SN ของชิ้นใหม่</summary>
        /// <param name="earlyAcceptMs">ใช้ SN ที่มาก่อนหน้าไม่เกินกี่ ms (0 = ไม่ใช้)</param>
        /// <returns>SN ที่มาก่อน Arm แล้วถูกใช้ (null = ไม่มี) + อายุ ms</returns>
        public (string Sn, long AgeMs) Arm(int earlyAcceptMs)
        {
            lock (sync)
            {
                pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                string sn = earlySn;
                long age = clock.ElapsedMilliseconds - earlyAt;
                earlySn = null;
                if (sn != null && earlyAcceptMs > 0 && age <= earlyAcceptMs && sn != lastTakenSn)
                {
                    pending.TrySetResult(sn);
                    lastTakenSn = sn;
                    return (sn, age);
                }
                return (null, 0);
            }
        }

        public void Disarm()
        {
            lock (sync) pending = null;
        }

        public SnPostResult Post(string sn)
        {
            lock (sync)
            {
                if (pending != null)
                {
                    if (!pending.TrySetResult(sn)) return SnPostResult.Ignored;
                    lastTakenSn = sn;
                    return SnPostResult.Taken;
                }
                if (sn == lastTakenSn) return SnPostResult.Ignored;
                earlySn = sn;
                earlyAt = clock.ElapsedMilliseconds;
                return SnPostResult.Stored;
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
