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
    ///   → รอ SN จาก Keyence → เขียน SN + อ่านกลับตรวจ → Burn Result (D200) = OK (1) → Done (M3030) = 1
    ///   → รอ Trigger = 0 (PLC เคลียร์เอง)
    ///   ผิดพลาดทุกจุด → Result = Error (2), Burn Result = Error (2) → Done = 1
    ///   แจ้ง PLC ไม่สำเร็จ (PLC หลุด) → จำไว้ เขียนซ้ำเมื่อต่อได้ ตราบที่ Trigger ยังเป็น 1 (ชิ้นเดิม) — กัน PLC รอ Done ค้าง
    /// </summary>
    public sealed class BurnWorkflow
    {
        private readonly PlcClient plc;
        private readonly BoardOperations board;
        private readonly SnInbox inbox;
        private readonly Func<AppSettings> settings;

        /// <summary>สัญญาณที่ยังแจ้ง PLC ไม่สำเร็จ (null = ไม่มี)</summary>
        private PlcSignal pendingSignal;

        private sealed class PlcSignal
        {
            public int? Result;   // null = ไม่ต้องเขียน Result (เขียนไปแล้ว)
            public int BurnResult;
            public string Text;   // ไว้แสดงใน Log
        }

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
                        Step(pendingSignal != null
                            ? "PLC ไม่ได้เชื่อมต่อ — รอต่อใหม่เพื่อแจ้งผล " + pendingSignal.Text
                            : "PLC ไม่ได้เชื่อมต่อ — รอต่อใหม่", StepKind.Error);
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

                    if (pendingSignal != null)
                    {
                        if (trigger && prevTrigger)
                        {
                            // ยังเป็นชิ้นเดิม → แจ้งผลซ้ำ
                            if (await TrySignalAsync(s, pendingSignal).ConfigureAwait(false))
                            {
                                Log?.Invoke("แจ้งผลให้ PLC ซ้ำสำเร็จ (" + pendingSignal.Text + ")");
                                pendingSignal = null;
                                Step($"รอ PLC เคลียร์ {s.TriggerAddress} = 0", StepKind.Waiting);
                            }
                            else
                            {
                                await Task.Delay(1000, ct).ConfigureAwait(false);
                                continue;
                            }
                        }
                        else
                        {
                            // PLC เคลียร์ Trigger ไปแล้ว (จัดการชิ้นนั้นเอง) → ห้ามเขียน Done ให้ชิ้นถัดไป
                            Log?.Invoke($"{s.TriggerAddress} = 0 แล้ว → ยกเลิกการแจ้งผลซ้ำ ({pendingSignal.Text})");
                            pendingSignal = null;
                        }
                    }

                    if (trigger && !prevTrigger)
                    {
                        prevTrigger = true;
                        await RunCycleAsync(s, ct).ConfigureAwait(false);
                        if (pendingSignal == null) Step($"รอ PLC เคลียร์ {s.TriggerAddress} = 0", StepKind.Waiting);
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
                if (pendingSignal != null) Log?.Invoke("หยุด Auto ขณะยังแจ้งผลให้ PLC ไม่สำเร็จ (" + pendingSignal.Text + ")");
                Log?.Invoke("หยุด Auto");
            }
        }

        private async Task RunCycleAsync(AppSettings s, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            string sn = "";
            string stage = "";
            bool ok = false;
            string reason = "";

            // รับเฉพาะ SN ของชิ้นนี้ (หลัง Trigger หรือมาก่อน Trigger ไม่เกิน SnEarlyAcceptMs)
            var early = inbox.Arm(s.SnEarlyAcceptMs);
            Log?.Invoke($"{s.TriggerAddress} = 1 → เริ่มชิ้นใหม่");
            if (early.Sn != null) Log?.Invoke($"ใช้ SN ที่สแกนมาก่อน Trigger {early.AgeMs} ms: {early.Sn}");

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
                ok = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Log?.Invoke("กด Stop ระหว่างทำงาน — ไม่ได้แจ้ง PLC");
                throw;
            }
            catch (Exception ex)
            {
                reason = $"{stage}: {ex.Message}";
                Log?.Invoke("ผิดพลาด → " + reason);
            }
            finally
            {
                inbox.Disarm();
            }

            // แจ้ง PLC แยกจากงาน board — แจ้งไม่สำเร็จไม่ทำให้ชิ้นที่ Burn ผ่านกลายเป็น ERROR
            var signal = ok
                ? new PlcSignal { Result = null, BurnResult = s.BurnResultOkValue,
                    Text = $"OK → {s.BurnResultAddress} = {s.BurnResultOkValue}, {s.DoneAddress} = 1" }
                : new PlcSignal { Result = s.ResultErrorValue, BurnResult = s.BurnResultErrorValue,
                    Text = $"ERROR → {s.ResultAddress} = {s.ResultErrorValue}, {s.BurnResultAddress} = {s.BurnResultErrorValue}, {s.DoneAddress} = 1" };
            bool signaled = await TrySignalAsync(s, signal).ConfigureAwait(false);
            if (signaled)
            {
                Log?.Invoke(signal.Text + $" ({sw.ElapsedMilliseconds} ms)");
            }
            else
            {
                pendingSignal = signal;
                Log?.Invoke("จะแจ้งผลซ้ำเมื่อต่อ PLC ได้ (ถ้า Trigger ยังเป็น 1)");
            }

            string logReason = reason;
            if (!signaled) logReason = (logReason.Length > 0 ? logReason + " / " : "") + "แจ้ง PLC ไม่สำเร็จในครั้งแรก";

            if (ok) Step(signaled ? $"OK  {sn}" : $"OK  {sn}  (รอแจ้ง PLC)", signaled ? StepKind.Ok : StepKind.Error);
            else Step("ERROR  " + reason, StepKind.Error);

            RunLog.AppendResult(s.LogFolder, sn, ok, logReason, sw.ElapsedMilliseconds);
            CycleFinished?.Invoke(sn, ok, reason);
        }

        /// <returns>true = เขียนครบ</returns>
        private async Task<bool> TrySignalAsync(AppSettings s, PlcSignal signal)
        {
            try
            {
                if (signal.Result.HasValue)
                    await plc.WriteValueAsync(s.ResultAddress, signal.Result.Value).ConfigureAwait(false);
                await plc.WriteValueAsync(s.BurnResultAddress, signal.BurnResult).ConfigureAwait(false);
                await plc.WriteValueAsync(s.DoneAddress, 1).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"แจ้งผลให้ PLC ไม่สำเร็จ ({signal.Text}): {ex.Message}");
                return false;
            }
        }

        private void Step(string text, StepKind kind) => StepChanged?.Invoke(text, kind);
    }
}
