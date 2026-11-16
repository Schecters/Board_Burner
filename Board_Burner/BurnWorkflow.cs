using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Board_Burner
{
    public enum StepKind { Idle, Waiting, Busy, Ok, Error }

    /// <summary>
    /// Flow อัตโนมัติ (1 รอบ Trigger = 1 ชิ้น):
    ///   รอ Trigger (M3031) 0→1 → เช็ก board (reg 99) → Result (D100) = OK → ล้าง board 17 คำสั่ง
    ///   → รอ SN จาก Keyence → เขียน SN + อ่านกลับตรวจ → Done (M3030) = 1 → รอ Trigger = 0 (PLC เคลียร์เอง)
    ///   ผิดพลาดทุกจุด → Result = Error (2) → Done = 1
    /// </summary>
    public sealed class BurnWorkflow
    {
        private readonly PlcClient plc;
        private readonly BoardOperations board;
        private readonly SnInbox inbox;
        private readonly Func<AppSettings> settings;

        public event Action<string, StepKind> StepChanged;
        public event Action<string> Log;
        /// <summary>(sn, ok, reason)</summary>
        public event Action<string, bool, string> CycleFinished;

        public BurnWorkflow(PlcClient plc, BoardOperations board, SnInbox inbox, Func<AppSettings> settings)
        {
            this.plc = plc;
            this.board = board;
            this.inbox = inbox;
            this.settings = settings;
        }

        public async Task RunAsync(CancellationToken ct)
        {
            bool prevTrigger = false;   // Trigger = 1 อยู่แล้วตอนเริ่ม → ถือว่ามีชิ้นงานรออยู่ เริ่มทันที
            bool waitingShown = false;
            Log?.Invoke("เริ่ม Auto");

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    AppSettings s = settings();

                    if (!plc.IsConnected)
                    {
                        Step("PLC ไม่ได้เชื่อมต่อ — รอต่อใหม่", StepKind.Error);
                        waitingShown = false;
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        continue;
                    }

                    bool trigger;
                    try
                    {
                        trigger = await plc.ReadBitAsync(s.TriggerAddress).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log?.Invoke($"อ่าน {s.TriggerAddress} ไม่ได้: {ex.Message}");
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        continue;
                    }

                    if (trigger && !prevTrigger)
                    {
                        prevTrigger = true;
                        await RunCycleAsync(s, ct).ConfigureAwait(false);
                        Step($"รอ PLC เคลียร์ {s.TriggerAddress} = 0", StepKind.Waiting);
                        waitingShown = false;
                    }
                    else if (!trigger)
                    {
                        prevTrigger = false;
                        if (!waitingShown)
                        {
                            Step($"รอชิ้นงาน ({s.TriggerAddress} = 1)", StepKind.Idle);
                            waitingShown = true;
                        }
                    }

                    await Task.Delay(Math.Max(20, s.PlcPollMs), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally
            {
                inbox.Disarm();
                Log?.Invoke("หยุด Auto");
            }
        }

        private async Task RunCycleAsync(AppSettings s, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            string sn = "";
            string stage = "";
            inbox.Arm(); // รับเฉพาะ SN ที่สแกนหลัง Trigger ของชิ้นนี้
            Log?.Invoke($"{s.TriggerAddress} = 1 → เริ่มชิ้นใหม่");

            try
            {
                stage = "เช็ก board";
                Step("กำลังเช็กการเชื่อมต่อ board", StepKind.Busy);
                board.EnsureOpen();
                ushort check = await board.CheckConnectionAsync().ConfigureAwait(false);
                Log?.Invoke($"board ตอบปกติ (register {s.CheckRegister} = {check})");

                stage = $"เขียน {s.ResultAddress}";
                await plc.WriteValueAsync(s.ResultAddress, s.ResultOkValue).ConfigureAwait(false);
                Log?.Invoke($"{s.ResultAddress} = {s.ResultOkValue}");

                stage = "ล้าง board";
                Step("กำลังล้างข้อมูลบน board", StepKind.Busy);
                await board.ClearAsync(null, ct).ConfigureAwait(false);
                Log?.Invoke($"ล้าง board ครบ {BoardOperations.ClearBlocks.Length} คำสั่ง");

                stage = "รอ SN";
                Step($"รอ SN จาก Keyence (≤ {s.SnWaitSeconds} วินาที)", StepKind.Waiting);
                sn = await inbox.WaitAsync(TimeSpan.FromSeconds(s.SnWaitSeconds), ct).ConfigureAwait(false);
                if (sn == null)
                {
                    sn = "";
                    throw new TimeoutException($"ไม่ได้รับ SN จาก Keyence ภายใน {s.SnWaitSeconds} วินาที");
                }
                Log?.Invoke($"ได้ SN: {sn}");
                string snError = BoardOperations.ValidateSn(sn, s.SnMaxLength);
                if (snError != null) throw new BoardException(snError);

                stage = "Burn SN";
                Step($"กำลัง Burn SN: {sn}", StepKind.Busy);
                await board.WriteSnAsync(sn).ConfigureAwait(false);
                if (s.VerifyAfterWrite)
                {
                    string readBack = await board.ReadSnAsync().ConfigureAwait(false);
                    if (readBack != sn) throw new BoardException($"อ่านกลับได้ \"{readBack}\" ไม่ตรงกับ \"{sn}\"");
                }

                stage = $"เขียน {s.DoneAddress}";
                await plc.WriteValueAsync(s.DoneAddress, 1).ConfigureAwait(false);
                Log?.Invoke($"{s.DoneAddress} = 1 (สำเร็จ, {sw.ElapsedMilliseconds} ms)");

                Step($"OK  {sn}", StepKind.Ok);
                Finish(s, sn, true, "", sw);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Log?.Invoke("กด Stop ระหว่างทำงาน — ไม่ได้แจ้ง PLC");
                throw;
            }
            catch (Exception ex)
            {
                string reason = $"{stage}: {ex.Message}";
                Log?.Invoke("ผิดพลาด → " + reason);
                Step("ERROR  " + reason, StepKind.Error);
                await SignalErrorAsync(s).ConfigureAwait(false);
                Finish(s, sn, false, reason, sw);
            }
            finally
            {
                inbox.Disarm();
            }
        }

        private async Task SignalErrorAsync(AppSettings s)
        {
            try
            {
                await plc.WriteValueAsync(s.ResultAddress, s.ResultErrorValue).ConfigureAwait(false);
                await plc.WriteValueAsync(s.DoneAddress, 1).ConfigureAwait(false);
                Log?.Invoke($"{s.ResultAddress} = {s.ResultErrorValue}, {s.DoneAddress} = 1");
            }
            catch (Exception ex)
            {
                Log?.Invoke($"แจ้ง Error ให้ PLC ไม่สำเร็จ: {ex.Message}");
            }
        }

        private void Finish(AppSettings s, string sn, bool ok, string reason, Stopwatch sw)
        {
            RunLog.AppendResult(s.LogFolder, sn, ok, reason, sw.ElapsedMilliseconds);
            CycleFinished?.Invoke(sn, ok, reason);
        }

        private void Step(string text, StepKind kind) => StepChanged?.Invoke(text, kind);
    }
}
