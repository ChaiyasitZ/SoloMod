# CLAUDE.md

SoloMod: trainer ส่วนตัวสำหรับเกม Steam แบบเล่นคนเดียว (Windows x64, .NET 10, WPF)

- สเปก: `PRD.md` เป็นแหล่งอ้างอิงหลัก ถ้าโค้ดกับ PRD ขัดกันให้ถามก่อน
- แผนปัจจุบัน: `docs/superpowers/plans/2027-01-01-phase-4-ui.md`
- สถานะ: Phase 1 ถึง 3 เสร็จ (Core engine, Profile, Steam, การเชื่อมต่อเกม, Hotkey) Phase 4 (UI) มีแผนแล้ว รอผู้ใช้อนุมัติก่อนเขียนโค้ด

ตอบผู้ใช้เป็นภาษาไทย ชื่อในโค้ดและ commit message เป็นภาษาอังกฤษ

## คำสั่ง

```powershell
.\scripts\build-dummygame.cmd                              # ต้องรันก่อน Integration Test
dotnet build SoloMod.slnx
dotnet test SoloMod.slnx --filter "Category=Unit"
dotnet test SoloMod.slnx --filter "Category=Integration"
```

เทส `Category=Desktop` กดปุ่มจริงและยึดหน้าจอราว 30 วินาที **ต้องขอผู้ใช้ก่อนรันทุกครั้ง** ถ้าไม่ตั้งตัวแปรนี้จะถูกข้าม ต้องเปิด NumLock ก่อนรัน

```powershell
$env:SOLOMOD_DESKTOP_TESTS = "1"; dotnet test SoloMod.slnx --filter "Category=Desktop"
```

ไม่ต้องรัน terminal เป็น Admin ถ้าเทสต้องใช้ Admin แปลว่ามีอะไรผิด

## กฎความปลอดภัย (ห้ามผ่อน)

- ห้ามเขียนโค้ดหลบ ปิด หรือซ่อนตัวจาก Anti-Cheat
- ห้ามเพิ่มทางปิดหรือข้าม `AntiCheatGuard` แม้เพื่อเทส ให้ใช้ `IProcessNameSource` ปลอมแทน
- การเขียนหน่วยความจำทุกทางต้องผ่าน `IProcessMemory` ซึ่งตรวจ `IWriteGate` ห้ามเรียก `WriteProcessMemory` จากที่อื่น
- Guard ตรวจไม่ได้ = ห้ามเขียน เมื่อ Blocked แล้วห้ามเขียนแม้แต่ restore
- การ attach ต้องมี `SinglePlayerConfirmed = true` จากผู้ใช้ ห้ามใส่ค่าเริ่มต้นเป็น `true`
- พัฒนาและทดสอบกับ DummyGame เท่านั้น ห้าม attach เกมจริงเว้นแต่ผู้ใช้สั่งชัดเจน

## กฎ Memory Engine

- Address ใช้ `nuint` ห้ามใช้ `int` หรือ `long` แทน
- offset ตัวสุดท้ายของ pointer chain **ไม่** dereference (PRD FR-03.1)
- เช็กทั้งผลลัพธ์และจำนวน bytes จริงของทุก `ReadProcessMemory` / `WriteProcessMemory`
- Journal ต้องลงดิสก์ก่อน patch เสมอ
- คืน page protection และ resume thread ใน `finally`
- การอ่านไม่สำเร็จระหว่างเล่นเป็นเรื่องปกติ (โหลดฉาก, เกมปิด) ให้คืนสถานะ ไม่ throw
- ห้ามใช้ `PROCESS_ALL_ACCESS`

## กฎ Hotkey

- ใช้ `RegisterHotKey` เท่านั้น ห้ามใช้ keyboard hook หรืออ่านปุ่มที่ไม่ได้จอง `SendInput` มีได้เฉพาะใน `SoloMod.Tests`
- จองปุ่มเฉพาะเมื่อเกม `Attached` และอยู่ด้านหน้า และตรวจหน้าต่างด้านหน้าอีกครั้งตอนรับปุ่ม
- `Register`, `Unregister` และ event ของ `IHotkeyDevice` อยู่บน thread ของ device เท่านั้น จากที่อื่นให้ใช้ `Post`

## ข้อตกลงโค้ด

- `SoloMod.Core` ห้ามอ้างอิง WPF
- P/Invoke อยู่ใน `NativeMethods.cs` ที่เดียว ใช้ `LibraryImport`, `SetLastError = true` และ `SafeHandle`
- แปลงตัวเลขด้วย `CultureInfo.InvariantCulture`
- Nullable เปิด และ warning เป็น error
- เขียนเทสก่อนโค้ด ติด `[Trait("Category", "Unit")]` หรือ `"Integration"` ทุกคลาส
- Integration Test ใช้คำสั่งและคำตอบของ DummyGame เพื่อซิงก์ ใช้การรอเวลาเฉพาะเทส Freeze และ Monitor

## จุดที่พลาดง่าย

- `DummyGame` RVA เปลี่ยนทุกครั้งที่ build ให้อ่านจากคำสั่ง `info` ห้าม hardcode
- `EnumProcessModulesEx` ล้มเหลวด้วย error 299 ได้ตอน process เพิ่งเปิด ให้ retry
- `CheatRunner.Disable` และ `DisableAll` รอการสแกนที่กำลังทำอยู่ ห้ามเรียกจาก UI thread
- `StateChanged` ของ `GameConnector` และ `TrainerSession` มาจาก background thread
- Windows แจ้ง `EVENT_SYSTEM_FOREGROUND` ก่อนที่ `GetForegroundWindow` จะเปลี่ยน ต้องตรวจซ้ำถี่ๆ หลังได้รับแจ้ง
- `Shift+NumPad` จองได้แต่ไม่มีวันทำงาน เพราะ Windows เปลี่ยนเป็นปุ่มอื่น
- `SuspendThread` คืนค่าก่อน thread หยุดจริง ต้องเรียก `GetThreadContext` เพื่อรอให้หยุด
- ไล่ thread ด้วย `NtGetNextThread` เท่านั้น Toolhelp snapshot ทำให้เกมค้างราว 95 ms ต่อการ patch หนึ่งครั้ง
- `global.json` ตรึง SDK 10 ไว้ แม้เครื่องมี SDK 11 สำหรับ csharp-ls
- `.exe` ที่ build แล้วรันไม่ได้ อาจเป็น Smart App Control ให้แจ้งผู้ใช้ ห้ามแก้ค่าความปลอดภัยเอง
