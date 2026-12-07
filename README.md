# Board Burner

โปรแกรม WinForms (.NET Framework 4.7.2) สำหรับ **ล้างข้อมูล และเขียน Serial Number (SN) ลง board** ผ่าน RS485 (Modbus RTU)
ทำงานอัตโนมัติตามสัญญาณ PLC และรับ SN จาก Keyence

## Flow อัตโนมัติ (1 รอบ Trigger = 1 ชิ้น)

```
PLC: M3031 = 1 (ชิ้นงานพร้อม)
  → เช็ก board: อ่าน register 99 ต้องได้ 263
      ไม่ตอบ / ค่าไม่ตรง → D100 = 2, D200 = 2, M3030 = 1 (จบ)
  → D100 = 1 (คุยกับ board ได้)
  → ล้าง board 17 คำสั่ง (เขียน 0 ทับ reg 0-31, 100-114, 64-68, 150-649)
  → รอ SN จาก Keyence (ค่าเริ่มต้น 10 วินาที, รับเฉพาะ SN ที่สแกนหลัง M3031 ขึ้น)
  → เขียน SN ลง reg 0-31 (สลับ byte) แล้วอ่านกลับตรวจ
  → D200 = 1 (Burn ผ่าน), M3030 = 1
  ผิดพลาดทุกจุด → D100 = 2, D200 = 2, M3030 = 1
  → รอ PLC เคลียร์ M3031 = 0 (PLC เคลียร์ M3030 / D100 / D200 เอง) → รับชิ้นถัดไป
```

Address และค่าทั้งหมด (M3031 / D100 / D200 / M3030 / ค่า OK-Error / COM / IP / เวลารอ ฯลฯ) **แก้ได้ใน Tab "ตั้งค่า"**
กด Save แล้วบันทึกลง `board_burner.cfg` ข้าง `.exe` — เปิดโปรแกรมครั้งหน้าใช้ค่าเดิม

## การต่ออุปกรณ์

| อุปกรณ์ | การต่อ | ค่าเริ่มต้น |
|---|---|---|
| PLC (Delta) | Modbus TCP (NModbus) | 192.168.1.30:502, slave 1 |
| Board | PC → USB ATEN UC232A (RS232) → UT-2201 ขั้ว **T/R+ / T/R-** → board | COM8, **9600 8E1**, slave 1 |
| Keyence SR-X100W | TCP data port (ASCII ปิดท้าย CR) | 192.168.1.99:9004 |

- board ต้องใช้ **Parity Even** — ตั้ง 8N1 แล้ว board จะไม่ตอบ (แต่ดักฟังยังอ่านออก)
- COM port เปิดได้ทีละโปรแกรม: ต้องปิดโปรแกรมเดิมของ board / `rs485_reader.py` ก่อน
- Keyence ตัวเดียวกับที่ Themister_Real ใช้ → ใช้ relay port ของ MES Bridge (เช่น 9005)

## หน้าจอ

- **การทำงาน**: ไฟสถานะ PLC / Board / Keyence + ปุ่ม Connect, ปุ่ม Start/Stop Auto, ป้ายขั้นตอนปัจจุบัน, SN และผลล่าสุด, ยอด OK/ERROR วันนี้, Log
- **Manual** (ใช้ได้ตอนหยุด Auto — ไม่สั่ง PLC): Check Board, Read SN, Clear Board, Write SN
- **ตั้งค่า**: แก้ทุกค่า / Save / ยกเลิกที่แก้ / คืนค่า Default (แก้ได้ตอนหยุด Auto)
- ตัวเลือก "ต่ออุปกรณ์เองตอนเปิดโปรแกรม" (ต่อใหม่เองทุก 3 วินาทีเมื่อหลุด) และ "เริ่ม Auto ต่อจากครั้งก่อน"

## Log

`D:\Board_Burner\logs\` (เปลี่ยนได้ในตั้งค่า)
- `yyyy-MM-dd.csv` — ผลแต่ละชิ้น: เวลา, SN, OK/ERROR, สาเหตุ, ใช้เวลา (ms)
- `events_yyyy-MM-dd.log` — ข้อความทั้งหมดที่ขึ้นบนหน้าจอ

## Build / ทดสอบ

```powershell
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" Board_Burner\Board_Burner.csproj /p:Configuration=Debug
Board_Burner\bin\Debug\Board_Burner.exe --selftest     # ตรวจเฟรม/CRC/SN เทียบค่าที่ดักได้จริง → selftest_result.txt
Board_Burner\bin\Debug\Board_Burner.exe --boardcheck   # อ่านอย่างเดียวจาก board จริง (reg 99 + SN) → boardcheck_result.txt
```

ไม่ต้องใช้ NuGet / อินเทอร์เน็ต — `NModbus.dll` (3.0.83, net46) อยู่ใน `Board_Burner/lib/`
