# CLAUDE.md — Board_Burner

โปรแกรม WinForms (.NET Framework 4.7.2) ล้างข้อมูล + เขียน Serial Number ลง board ผ่าน RS485 (Modbus RTU)
ตามสัญญาณ PLC (Modbus TCP) และรับ SN จาก Keyence (TCP) — ภาพรวม / Flow ดู `README.md`

## กติกา
- แก้เสร็จทุกครั้ง: Build ผ่าน + `--selftest` ผ่าน → `git commit` → `git push` ทันที (remote: GitHub `Board_Burner`, private)
- เครื่อง dev: `git` อาจไม่อยู่ใน PATH → `& "$env:ProgramFiles\Git\cmd\git.exe"`
- ห้าม commit `*.cfg` (ค่าตั้งของเครื่อง), `logs/`, `bin/`, `obj/`
- UI สร้างด้วยโค้ดใน `MainForm.cs` (ไม่มี Designer) — เพิ่มค่าตั้งใหม่ = เพิ่ม Property ใน `AppSettings.cs` (Category / DisplayName / Description) แล้วจะขึ้นใน Tab ตั้งค่า + บันทึกลง cfg เอง
- ไม่ต้องใช้ NuGet: `NModbus.dll` อยู่ใน `Board_Burner/lib/`
- Build: `& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" Board_Burner\Board_Burner.csproj /p:Configuration=Debug`
- ทดสอบ: `Board_Burner.exe --selftest` (ไม่ต้องต่ออุปกรณ์) / `--boardcheck` (อ่านอย่างเดียวจาก board จริง)

## ไฟล์
| ไฟล์ | หน้าที่ |
|---|---|
| `AppSettings.cs` | ค่าตั้งทั้งหมด + Load/Save `board_burner.cfg` (key=value) + Validate |
| `PlcClient.cs` | Modbus TCP (NModbus) + `TryParseAddress` (M=Coil n, D=Register n, X=24576+, Y=40960+ — เหมือน Themister_Real) |
| `BoardRtuClient.cs` | Modbus RTU บน SerialPort: CRC16, FC03, FC10, retry, ตัด echo |
| `BoardOperations.cs` | เช็ก board / ล้าง 17 คำสั่ง / Encode-Decode SN (สลับ byte) |
| `BurnWorkflow.cs` | Flow อัตโนมัติ (รอ Trigger → ... → Done) |
| `SnInbox.cs` | รับ SN จาก Keyence เฉพาะช่วงหลัง Trigger ของชิ้นนั้น |
| `KeyenceScanner.cs` | คัดลอกจาก Themister_Real |
| `RunLog.cs` | Log CSV ผลรายชิ้น + events log |
| `SelfTest.cs` | `--selftest` / `--boardcheck` |

## Protocol ของ board (ดักจากโปรแกรมเดิม + ทดสอบกับ board จริง 2026-11-16)
- **9600 8E1** (8N1 board ไม่ตอบ), slave 1, Modbus RTU, CRC16 low byte ก่อน
- ต่อผ่าน ATEN UC232A + UT-2201 ที่ขั้ว T/R+ / T/R- (ตอนแรกไม่ตอบเพราะต่อสาย/ไฟไม่ถูก)
- เช็กเชื่อมต่อ: FC03 reg 99 → 263 (`01 03 00 63 00 01 74 14` → `01 03 02 01 07 F8 16`)
- ล้าง: FC10 เขียน 0 ตามลำดับ reg 0-31, 100-114, 64, 65, 66, 67, 68, 150-199, ..., 600-649 (17 คำสั่ง, CRC ตรวจใน selftest)
- SN: FC10 reg 0 จำนวน 32 register (64 byte ASCII เติม 0) — **สลับ byte ในแต่ละ register** ("AB" ส่ง `42 41`)
  ไม่สลับ → เขียน "ABC12345" ได้ "BA1C3254" บน board / SN มีช่องว่างได้ (เช่น `AFB0612LBA02A026B392138 Y`)
- โปรแกรมเดิมอ่านวน: reg 0-4, 100-114, 64-68, 150-154, 98 (ความหมายส่วนอื่นยังไม่รู้)
- RS485 คุยได้ทีละ master — ห้ามเปิดโปรแกรมเดิมของ board พร้อมกัน

## ยังไม่ได้ทำ / ข้อควรรู้
- ยังไม่ได้ทดสอบ Flow กับ PLC / Keyence จริง และยังไม่ได้รัน `--boardcheck` กับ board (ตอน build ครั้งแรก USB adapter ไม่ได้เสียบ)
- D100 = 1 เขียนหลังเช็ก board ผ่าน (ก่อนล้าง) ตามที่ขอ; D200 (`BurnResultAddress`) = ผล Burn เขียนตอนจบชิ้นคู่กับ Done (ผ่าน 1 / ไม่ได้ 2)
- กด Stop ระหว่างทำงาน → ไม่แจ้ง PLC (ไม่เขียน D100 / D200 / M3030)
- แจ้งผล PLC ไม่สำเร็จ (PLC หลุด) → จำไว้ เขียนซ้ำเมื่อต่อได้ เฉพาะตอน Trigger ยังเป็น 1 (ชิ้นเดิม); Burn ผ่านแต่แจ้ง PLC ไม่ได้ยังนับ OK
- SN ที่ Keyence ส่งมาก่อนโปรแกรมเห็น Trigger ใช้ได้ภายใน `SnEarlyAcceptMs` (default 2000) ยกเว้น SN ซ้ำกับชิ้นก่อน
- `BoardRtuClient.ScanResponse` ตัด echo (ทยอยเข้าได้) + ข้าม byte ขยะ — ข้อมูลเหมือน echo แต่ CRC ถูก รอสายเงียบ 50 ms ก่อนรับ
