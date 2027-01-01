# CLAUDE.md

SoloMod: trainer ส่วนตัวสำหรับเกม Steam แบบเล่นคนเดียว (Windows x64, .NET 10, WPF)

- สเปก: `PRD.md` เป็นแหล่งอ้างอิงหลัก ถ้าโค้ดกับ PRD ขัดกันให้ถามก่อน
- แผนล่าสุด: `docs/superpowers/plans/2027-01-01-phase-4-ui.md`
- สถานะ: Phase 1 ถึง 4 เสร็จ (Core engine, Profile, Steam, การเชื่อมต่อเกม, Hotkey, UI) ยังไม่เคยใช้กับเกมจริง

ตอบผู้ใช้เป็นภาษาไทย ชื่อในโค้ดและ commit message เป็นภาษาอังกฤษ

## คำสั่ง

```powershell
.\scripts\build-dummygame.cmd                              # ต้องรันก่อน Integration Test
dotnet build SoloMod.slnx
dotnet test SoloMod.slnx --filter "Category=Unit"
dotnet test SoloMod.slnx --filter "Category=Integration"
dotnet run --project src/SoloMod.UI                        # เปิดแอป ใช้ -- --data <โฟลเดอร์> เพื่อไม่แตะข้อมูลจริง
```

เทส `Category=Desktop` กดปุ่มจริงและยึดหน้าจอราว 1 นาที (รวมเทสที่เปิดแอปจริง) **ต้องขอผู้ใช้ก่อนรันทุกครั้ง** ถ้าไม่ตั้งตัวแปรนี้จะถูกข้าม ต้องเปิด NumLock ก่อนรัน

```powershell
$env:SOLOMOD_DESKTOP_TESTS = "1"; dotnet test SoloMod.slnx --filter "Category=Desktop"
```

เทสสิทธิ์ Admin แยกไว้ต่างหาก ต้องขอผู้ใช้เช่นกัน เพราะผู้ใช้ต้องกดยอมรับหน้าต่างของ Windows 2 ครั้ง

```powershell
$env:SOLOMOD_ADMIN_TESTS = "1"; dotnet test SoloMod.slnx --filter "FullyQualifiedName~RestartAsAdministrator_ReachesTheGame"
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

## กฎ UI

- View model ใช้บน UI thread เท่านั้น งานของ Core เรียกผ่าน `Services.Run` และส่งผลกลับด้วย `Dispatcher.BeginInvoke` ห้ามใช้ `Dispatcher.Invoke` หรือรอ task บน UI thread (ยกเว้น `App.CloseInAHurry` ตอน Windows ปิดเครื่องหรือแอปพัง)
- สวิตช์แสดงสิ่งที่เกิดขึ้นจริงจาก Core ไม่ใช่สิ่งที่ผู้ใช้กด
- ห้ามเพิ่มตัวเลือกให้จำคำยืนยันเล่นคนเดียว หรือปิด Guard ทั้งในหน้าจอ ไฟล์ตั้งค่า และ command line
- ทุก control ที่กดได้ต้องมี `AutomationId` และชื่อ เพราะเทส Desktop และโปรแกรมอ่านหน้าจอใช้
- ข้อความบนหน้าจอเป็นภาษาไทย ส่วน Log เป็นภาษาอังกฤษ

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
- WPF เรียก `OnStartup` ทุกครั้งที่สร้าง `App` แม้ในเทส โปรแกรมจึงเริ่มจาก `Program.Main` เท่านั้น
- `global.json` ตรึง SDK 10 ไว้ แม้เครื่องมี SDK 11 สำหรับ csharp-ls
- `.exe` ที่ build แล้วรันไม่ได้ อาจเป็น Smart App Control ให้แจ้งผู้ใช้ ห้ามแก้ค่าความปลอดภัยเอง
