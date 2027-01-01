# Phase 3: Global Hotkey Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** กดปุ่มในเกมแล้ว cheat เปิดหรือปิดพร้อมเสียง โดยปุ่มไม่มีผลกับโปรแกรมอื่น

**Architecture:** `WindowsHotkeyDevice` มี thread ของตัวเองที่รับ `WM_HOTKEY` และรู้ว่าหน้าต่างไหนอยู่ด้านหน้า `HotkeyService` ตัดสินใจว่าจะจองปุ่มของเกมไหนเมื่อไร และส่งการกดไปที่ `CheatRunner.TriggerAsync` ตัว service เทสได้ทั้งหมดด้วย device ปลอม จึงเหลือส่วนที่ต้องกดปุ่มจริงน้อยที่สุด

**Tech Stack:** .NET 10, C#, P/Invoke (`user32.dll`, `winmm.dll`), xUnit, C++17 + Direct3D 11 (เฉพาะหน้าต่างทดสอบ)

**Spec:** `PRD.md` v1.2 (FR-04, D6)

## Global Constraints

- ข้อจำกัดของ Phase 1 และ 2 กับกฎใน `CLAUDE.md` ยังมีผลทั้งหมด
- ไม่เพิ่ม NuGet package และ P/Invoke ใหม่ทั้งหมดอยู่ใน `NativeMethods.cs`
- ใช้ `RegisterHotKey` พร้อม `MOD_NOREPEAT` เท่านั้น ห้ามใช้ `WH_KEYBOARD_LL`, `GetAsyncKeyState` หรือวิธีอื่นที่เห็นปุ่มที่ไม่ได้จอง
- จองปุ่มเฉพาะเมื่อ `Attached` และหน้าต่างของ process นั้นอยู่ด้านหน้า คืนทันทีเมื่อสลับออก
- สถานะเปลี่ยนและสั่งเล่นเสียงภายใน 200 ms หลังกด
- โค้ดหลักห้ามจำลองการกดปุ่ม `SendInput` มีได้เฉพาะใน `SoloMod.Tests`
- ไม่มี UI และไม่มีการแก้ปุ่มใน Phase นี้

## ผลการวัดก่อนเขียนแผน (เครื่องพัฒนา, 2027-01-01)

| เรื่อง | ผล | ผลต่อแผน |
|---|---|---|
| จองปุ่มโดยไม่มีหน้าต่าง | ได้ ปุ่มผูกกับ thread ที่จอง | ใช้ thread เดียวสำหรับจอง คืน และรับข้อความ |
| จองปุ่มที่มีเจ้าของแล้ว | error 1409 | ใช้แยกสถานะ "โปรแกรมอื่นจองไว้" |
| คืนปุ่มจาก thread อื่น | ไม่ได้ (error 1419) | ทุกคำสั่งต้องผ่าน `Post` |
| จอง 21 ปุ่ม / คืน 21 ปุ่ม | 0.05 ms / 10.5 ms | จองและคืนทุกครั้งที่สลับหน้าต่างได้ |
| `SetWinEventHook` สำหรับหน้าต่างด้านหน้า | ติดตั้งได้ด้วยสิทธิ์ปกติ | ไม่ต้องวนถาม |
| `PlaySoundW` จากหน่วยความจำ | คืนค่าใน 0.1 ms (ครั้งแรก 6.5 ms) | ไม่ต้องมีไฟล์เสียงหรือ package |
| สแกนโค้ด 200 MiB ไม่รวมเวลาอ่านข้าม process | 24–147 ms ตาม pattern | สแกนล่วงหน้าตอน attach ไม่รอให้กดปุ่มก่อน |

## ข้อขัดแย้งกับ PRD ที่ต้องตัดสินใจ

PRD FR-04 ให้ใช้ `NumPad0`–`NumPad9` ร่วมกับ `Shift` ได้ แต่เมื่อ NumLock เปิด Windows จะเปลี่ยน `Shift+NumPad1` เป็นปุ่ม `End` จึงจองสำเร็จแต่ไม่มีวันทำงาน ([คำอธิบายของ Microsoft](https://devblogs.microsoft.com/oldnewthing/20040906-00/?p=37953))

**แผนนี้เลือก:** Profile ที่ใช้ `Shift` กับ NumPad ยังโหลดได้ แต่แจ้ง warning และไม่ผูกปุ่มนั้น ส่วน `Ctrl+NumPad`, `Alt+NumPad` และ `Shift+F1`–`F11` ใช้ได้ตามเดิม การอนุมัติแผนนี้คือการอนุมัติให้แก้ PRD ข้อนี้ด้วย

## Review Focus

1. กดปุ่มจังหวะเดียวกับที่สลับออกจากเกม: ต้องไม่สั่ง cheat (Task 2)
2. กดปุ่มรัวขณะ cheat ยังสแกนไม่เสร็จ: ต้องไม่สะสมเป็นเปิด-ปิด-เปิด (Task 2)
3. โปรแกรมอื่นจองปุ่มไว้: เห็นคำเตือนใน UI แม้หน้าต่างเกมไม่ได้อยู่ด้านหน้าแล้ว และปุ่มอื่นยังใช้ได้ (Task 2)
4. เปิดสองเกมที่ใช้ปุ่มเดียวกัน: สั่งเฉพาะเกมที่อยู่ด้านหน้า (Task 2)
5. Reload แล้ว Profile เปลี่ยนปุ่มขณะอยู่ในเกม: ปุ่มเก่าถูกคืนและปุ่มใหม่ใช้ได้ทันที (Task 2)

## โครงไฟล์

| ไฟล์ | หน้าที่ |
|---|---|
| `src/SoloMod.Core/Hotkeys/IHotkeyDevice.cs` | สิ่งที่ service ต้องการจาก Windows |
| `src/SoloMod.Core/Hotkeys/WindowsHotkeyDevice.cs` | thread, การจองปุ่ม, หน้าต่างด้านหน้า, NumLock |
| `src/SoloMod.Core/Hotkeys/HotkeyService.cs` | กติกาว่าจองเมื่อไรและกดแล้วทำอะไร |
| `src/SoloMod.Core/Hotkeys/CheatSounds.cs` | เสียงเปิด ปิด และผิดพลาด |
| `src/SoloMod.Tests/Fakes/FakeHotkeyDevice.cs`, `FakeCheatSounds.cs` | ตัวแทนสำหรับ Unit Test |
| `src/SoloMod.Tests/Harness/RealKeyboard.cs` | กดปุ่มจริงในเทส Desktop |
| `src/DummyGame/window.cpp`, `window.h` | หน้าต่างทดสอบแบบ Borderless และ Fullscreen |

---

### Task 1: สั่ง cheat ด้วยคำสั่งเดียว และสแกนล่วงหน้า

**Files:** Modify `Profiles/CheatRunner.cs`, `Sessions/TrainerSession.cs` · Test `Unit/CheatRunnerTests.cs`, `Integration/CheatRunnerIntegrationTests.cs`

**Interfaces — Produces:**

```csharp
public enum TriggerResult { On, Off, Applied, Failed }

// CheatRunner
public Task<TriggerResult> TriggerAsync(string cheatId, CancellationToken ct);
public Task PrepareAsync(CancellationToken ct);

// TrainerSession
public Task LocatePatchAsync(PatchDefinition patch, CancellationToken ct);
```

- `TriggerAsync`: patch และ freeze สลับเปิด-ปิด ส่วน `set` เขียนค่าเริ่มต้นของ Profile หนึ่งครั้ง การดูว่าเปิดอยู่หรือไม่ต้องอยู่ในช่วงที่ถือ `_operation` เดียวกับการสลับ
- คืน `Failed` เมื่อ patch ถอนไม่ออก หรือ `set` ได้สถานะที่ไม่ใช่ `Ok` ความล้มเหลวอื่นโยน exception เหมือน `EnableAsync`
- `PrepareAsync`: หาตำแหน่งของ cheat ที่มี hotkey ทุกตัว ตัวที่หาไม่พบเป็น warning ใน Log และไม่หยุดตัวอื่น ไม่เขียนอะไรลงเกม
- ตำแหน่งที่พบถูกจำไว้ต่อ session `EnablePatchAsync` ใช้ตำแหน่งที่จำไว้ก่อน ถ้าเจอ `CodeMismatchException` ให้ลืมตำแหน่งนั้นแล้วโยนต่อ การเทียบ `expected_bytes` ก่อนเขียนยังทำทุกครั้ง

- [ ] **Step 1:** เขียน Unit Test
  - Patch: เรียกสองครั้งได้ `On` แล้ว `Off` และ bytes กลับเหมือนเดิม
  - Freeze: `On` แล้ว `Off` และค่าปัจจุบันยังอยู่
  - `set`: `Applied` และค่าเท่ากับ default, อ่าน pointer ไม่ได้ได้ `Failed`
  - Patch ที่ `BusyCode`: ครั้งที่สองได้ `Failed` และยังอยู่ใน `ActiveCheats`
  - เรียกพร้อมกัน 2 ครั้ง: ได้ `On` หนึ่งครั้งและ `Off` หนึ่งครั้ง
  - หลัง `PrepareAsync`: เปิด patch ได้โดย `ReadCount` เพิ่มไม่เกิน 5 และ `WriteCount` กับ `CodeWriteCount` เป็น 0 ก่อนเปิด
  - `PrepareAsync` ที่มี pattern หนึ่งตัวหาไม่พบ: ไม่ throw, มี warning หนึ่งรายการ และตัวอื่นพร้อม
  - โค้ดถูกแก้หลังจำตำแหน่ง: โยน `CodeMismatchException` ครั้งแรก และครั้งต่อไปสแกนใหม่
- [ ] **Step 2:** เขียน Integration Test: สลับทั้งสามชนิดกับ DummyGame แล้ว `status` ตรง
- [ ] **Step 3:** รัน `dotnet test SoloMod.slnx --filter "FullyQualifiedName~CheatRunner"` Expected: FAIL เพราะไม่มี `TriggerAsync`
- [ ] **Step 4:** เขียนโค้ด
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: toggle cheats with one call and locate them early`

---

### Task 2: HotkeyService

**Files:** Create `Hotkeys/IHotkeyDevice.cs`, `HotkeyService.cs`, `Tests/Fakes/FakeHotkeyDevice.cs`, `FakeCheatSounds.cs` · Modify `Sessions/GameConnector.cs`, `Profiles/ProfileParser.cs`, `PRD.md` · Test `Unit/HotkeyServiceTests.cs`, `Unit/ProfileParserTests.cs`, `Unit/GameConnectorReloadTests.cs`

**Interfaces**
- Consumes: `CheatRunner.TriggerAsync`, `CheatRunner.PrepareAsync`
- Produces:

```csharp
public enum HotkeyRegistration { Registered, TakenByOtherProgram, Failed }
public interface IHotkeyDevice : IDisposable                                        // event และ Register/Unregister อยู่บน thread ของ device
{
    int ForegroundProcessId { get; }                                                // อ่านสดทุกครั้ง, 0 = ไม่มี
    bool IsNumLockOn { get; }
    event Action? ForegroundChanged;
    event Action? NumLockChanged;
    event Action<Hotkey>? Pressed;
    HotkeyRegistration Register(Hotkey hotkey);
    void Unregister(Hotkey hotkey);
    void Post(Action action);                                                       // เรียกได้จากทุก thread, หลัง Dispose ไม่ทำอะไร
}

public enum CheatSound { On, Off, Error }
public interface ICheatSounds { void Play(CheatSound sound); }                      // ไม่รอจนเล่นจบ ไม่ throw

public enum HotkeyStatus { Inactive, Ready, TakenByOtherProgram, Duplicate, NumLockOff, Failed }
public sealed record HotkeyBinding(string CheatId, Hotkey Hotkey, HotkeyStatus Status);
public sealed class HotkeyService(IHotkeyDevice device, ICheatSounds sounds, ActivityLog log) : IAsyncDisposable
{
    public void Watch(GameConnector game);
    public void Unwatch(GameConnector game);
    public IReadOnlyList<HotkeyBinding> BindingsOf(GameConnector game);             // เฉพาะ cheat ที่มี hotkey ตามลำดับใน Profile
    public event Action<GameConnector>? BindingsChanged;
    public event Action<GameConnector, string, TriggerResult>? Triggered;           // string คือ cheat ID
}

// GameConnector
public int? ProcessId { get; }                                                      // มีเฉพาะตอน Attached
public event Action? ProfileReplaced;                                               // หลัง ReplaceProfileAsync สำเร็จ, นอก lock
```

**กติกา**

- มี service เดียวต่อแอปและเฝ้าได้หลายเกม เมื่อหน้าต่างด้านหน้าหรือสถานะเปลี่ยน ให้คืนปุ่มของเกมเดิมครบก่อนจองของเกมใหม่
- ตอนรับ `Pressed` ให้อ่าน `ForegroundProcessId` อีกครั้ง ไม่ตรงกับเกมที่จองไว้ให้ทิ้ง เพราะข้อความอาจค้างในคิวก่อนคืนปุ่ม
- การสั่ง cheat ทำนอก thread ของ device ถ้า cheat เดียวกันยังทำงานไม่เสร็จให้ทิ้งการกดใหม่
- เสียง: `On` และ `Applied` → On, `Off` → Off, `Failed` หรือ exception → Error
- เป็น `Attached` แล้วเรียก `PrepareAsync` หนึ่งครั้งในพื้นหลัง และอีกครั้งหลัง `ProfileReplaced`
- `BindingsOf` แสดงสถานะตามลำดับความสำคัญ: `Duplicate` (cheat ตัวแรกใน Profile ได้ปุ่ม) → ผลการจองล่าสุดที่ไม่สำเร็จ → `NumLockOff` → `Ready` ผลการจองล่าสุดยังอยู่หลังสลับออกจากเกม เพราะผู้ใช้เห็น UI ตอนนั้น และถูกล้างเมื่อไม่ได้ `Attached`
- NumLock ปิดยังจองปุ่ม NumPad ไว้ เพื่อให้ใช้ได้ทันทีเมื่อเปิด NumLock
- สถานะที่ใช้ไม่ได้บันทึกเป็น warning ครั้งเดียวจนกว่าจะเปลี่ยน
- `DisposeAsync` คืนปุ่มทั้งหมดและรอคำสั่งที่ค้าง แต่ไม่ dispose device หรือ connector

- [ ] **Step 1:** เขียนเทส service ด้วย `FakeHotkeyDevice` (รัน `Post` ทันที, จำลำดับ Register/Unregister) และ `FakeGame`
  - ยังไม่ `Attached` หรือเกมไม่อยู่ด้านหน้า: ไม่มีปุ่มถูกจอง
  - เกมมาด้านหน้า: จองครบ สลับออก: คืนครบ กลับเข้ามา: จองใหม่
  - เกมปิดหรือ `Blocked` ขณะอยู่ด้านหน้า: คืนครบ
  - กด: cheat เปิดและมีเสียง On, กดอีกครั้ง: ปิดและมีเสียง Off
  - `Pressed` มาหลัง `ForegroundProcessId` เปลี่ยนไปแล้ว: ไม่มีอะไรเกิดขึ้น
  - กด 3 ครั้งขณะคำสั่งแรกยังไม่เสร็จ (กั้นด้วย `BeforeWriteCode`): สั่งครั้งเดียว
  - Patch ที่หา pattern ไม่พบ: เสียง Error และ service ยังรับปุ่มถัดไป
  - ปุ่มที่โปรแกรมอื่นจอง: `TakenByOtherProgram`, ปุ่มอื่นยังเป็น `Ready`, สถานะยังอยู่หลังสลับออก และลองจองใหม่เมื่อกลับเข้าเกม
  - ปุ่มซ้ำใน Profile: ตัวแรก `Ready` ตัวที่สอง `Duplicate` และ Register ถูกเรียกครั้งเดียว
  - NumLock ปิด: ปุ่ม NumPad เป็น `NumLockOff`, ปุ่ม F ยังเป็น `Ready`, เปิด NumLock แล้วเป็น `Ready`
  - สองเกมใช้ปุ่มเดียวกัน: สลับระหว่างกันแล้วคืนก่อนจอง และสั่งเฉพาะเกมด้านหน้า
  - Reload เปลี่ยน `F1` เป็น `F2`: คืน `F1` จอง `F2` โดยไม่ต้องสลับหน้าต่าง
  - `DisposeAsync` ระหว่างคำสั่งค้าง: รอจนเสร็จ คืนปุ่ม และไม่มีเสียงหลังจากนั้น
- [ ] **Step 2:** เขียนเทส Parser: `Shift+NumPad1` และ `Ctrl+Shift+NumPad1` ได้ cheat ที่ `Hotkey` เป็น null พร้อม warning ที่ `cheats[0].hotkey`, `Ctrl+NumPad1` และ `Shift+F1` ไม่มี warning
- [ ] **Step 3:** เขียนเทส connector: `ProcessId` มีเฉพาะตอน `Attached`, `ProfileReplaced` ยิงหนึ่งครั้งเมื่อสำเร็จ และไม่ยิงเมื่อมี patch ค้าง
- [ ] **Step 4:** รัน `dotnet test SoloMod.slnx --filter "FullyQualifiedName~HotkeyServiceTests|FullyQualifiedName~ProfileParserTests|FullyQualifiedName~GameConnector"` Expected: FAIL
- [ ] **Step 5:** เขียนโค้ด ให้ state ทั้งหมดของ service เปลี่ยนเฉพาะบน thread ของ device และแก้ PRD FR-04 เรื่อง `Shift` กับ NumPad
- [ ] **Step 6:** รันซ้ำ Expected: PASS
- [ ] **Step 7:** Commit `feat: bind hotkeys to the game in front`

---

### Task 3: WindowsHotkeyDevice

**Files:** Create `Hotkeys/WindowsHotkeyDevice.cs` · Modify `Memory/NativeMethods.cs` · Test `Integration/WindowsHotkeyDeviceTests.cs`

**Interfaces — Produces:** `public sealed class WindowsHotkeyDevice : IHotkeyDevice` constructor คืนค่าเมื่อ thread พร้อมรับข้อความแล้ว

- Thread พื้นหลังหนึ่งตัวใช้ `GetMessageW` และ `Post` ปลุกด้วย `PostThreadMessageW(WM_APP)` ต้องเรียก `PeekMessageW` หนึ่งครั้งก่อนบอกว่าพร้อม เพื่อให้คิวข้อความถูกสร้าง
- ID ของปุ่มคือ `(Modifiers << 8) | VirtualKey` และอ่านปุ่มที่กดจาก `lParam` ของ `WM_HOTKEY`
- หน้าต่างด้านหน้าใช้ `SetWinEventHook(EVENT_SYSTEM_FOREGROUND, WINEVENT_OUTOFCONTEXT)` เก็บ delegate ไว้ตลอดอายุของ hook
- NumLock อ่านด้วย `GetKeyState(VK_NUMLOCK)` เฉพาะปุ่มนี้ ตรวจทุก 1 วินาทีด้วย `SetTimer` และทุกครั้งที่หน้าต่างด้านหน้าเปลี่ยน
- Handler ที่ throw ต้องไม่ทำให้ thread ตาย `Dispose` คืนปุ่มและ hook บน thread นั้นแล้วรอให้จบ ถ้าเรียกจาก thread ของ device เองต้องไม่ค้าง

- [ ] **Step 1:** เขียน Integration Test โดยใช้เฉพาะ `Ctrl+Alt+Shift+F11` และไม่จำลองการกดปุ่ม
  - จองได้ `Registered`, device ตัวที่สองได้ `TakenByOtherProgram`, คืนแล้วตัวที่สองจองได้
  - `Dispose` แล้วปุ่มว่าง แม้ไม่ได้เรียก `Unregister`
  - ส่ง `WM_HOTKEY` เข้าคิวของ thread ด้วย `PostThreadMessageW`: `Pressed` ได้ `Hotkey` ตรงกัน
  - Handler ที่ throw: การ `Post` ครั้งถัดไปยังทำงาน
  - `Post` จาก 8 thread พร้อมกัน 1,000 ครั้ง: ทำครบและอยู่บน thread เดียวกันทั้งหมด
  - `Dispose` จากใน `Post`: จบภายใน 5 วินาที และ `Post` หลัง `Dispose` ไม่ throw
  - `ForegroundProcessId` มากกว่า 0 บนเครื่องที่มีหน้าจอ
- [ ] **Step 2:** รันคลาสนี้ Expected: FAIL
- [ ] **Step 3:** เขียนโค้ด
- [ ] **Step 4:** รันซ้ำ 10 รอบ Expected: PASS ทุกรอบ
- [ ] **Step 5:** Commit `feat: receive hotkeys from Windows`

---

### Task 4: เสียง

**Files:** Create `Hotkeys/CheatSounds.cs` · Modify `Memory/NativeMethods.cs` · Test `Unit/CheatSoundsTests.cs`

**Interfaces — Produces:**

```csharp
public sealed class CheatSounds(ActivityLog log) : ICheatSounds
{
    internal static byte[] CreateWave(CheatSound sound);                            // PCM 16-bit mono 44.1 kHz
}
```

| เสียง | โทน |
|---|---|
| On | 660 Hz แล้ว 880 Hz ช่วงละ 60 ms |
| Off | 880 Hz แล้ว 660 Hz ช่วงละ 60 ms |
| Error | 220 Hz สองครั้ง ครั้งละ 80 ms เว้น 40 ms |

- ความดังสูงสุด 25% ของเต็มสเกล และมี fade 5 ms ที่หัวท้ายของทุกโทนเพื่อไม่ให้มีเสียงแตก
- เล่นด้วย `PlaySoundW(SND_MEMORY | SND_ASYNC | SND_NODEFAULT)` จากหน่วยความจำ native ที่จองครั้งเดียวและไม่คืนจนจบโปรแกรม เพราะ Windows ยังอ่านอยู่หลังฟังก์ชันคืนค่า
- เล่นไม่ได้ (เช่น ไม่มีอุปกรณ์เสียง) ให้บันทึก warning ครั้งเดียวและทำงานต่อ

- [ ] **Step 1:** เขียนเทส: header ของ WAV ถูกต้อง, ความยาวตรงตาราง, ไม่มี sample เกิน 25%, sample แรกและสุดท้ายเป็น 0, ทั้งสามเสียงต่างกัน, ความถี่จากการนับ zero crossing ตรงกับตารางภายใน 5%
- [ ] **Step 2:** รันคลาสนี้ Expected: FAIL
- [ ] **Step 3:** เขียนโค้ด
- [ ] **Step 4:** รันซ้ำ Expected: PASS เทสชุดนี้ไม่เล่นเสียงออกลำโพง
- [ ] **Step 5:** Commit `feat: play sounds for cheats`

---

### Task 5: ทดสอบด้วยปุ่มจริงในหน้าต่างทดสอบ

**Files:** Create `src/DummyGame/window.cpp`, `window.h`, `Tests/Harness/RealKeyboard.cs`, `Tests/Desktop/HotkeyDesktopTests.cs` · Modify `src/DummyGame/main.cpp`, `scripts/build-dummygame.cmd`, `Harness/DummyGameProcess.cs`, `CLAUDE.md`, `PRD.md`

**DummyGame**
- คำสั่ง `window borderless`, `window fullscreen` และ `window close` เปิดหน้าต่างบน thread แยกและตอบหลังหน้าต่างพร้อม
- Borderless เป็น `WS_POPUP` เต็มจอ ส่วน Fullscreen ใช้ D3D11 swap chain กับ `SetFullscreenState(TRUE)` และต้องออกจาก fullscreen ก่อนทำลาย
- `status` เพิ่ม `key_count` คือจำนวน `WM_KEYDOWN` ที่หน้าต่างได้รับ ใช้พิสูจน์ว่าปุ่มถูกคืนจริง

**เทส Desktop**
- ติด `[Trait("Category", "Desktop")]` แยกจาก Unit และ Integration เพราะยึดหน้าจอและคีย์บอร์ดจริงราว 30 วินาที **ต้องขอผู้ใช้ก่อนรันทุกครั้ง**
- `RealKeyboard.Press(key, expectedProcessId)` ใช้ `SendInput` แบบ scan code และต้องตรวจทันทีก่อนส่งว่าหน้าต่างด้านหน้าเป็นของ DummyGame ที่เทสเปิดเอง ไม่ใช่ให้หยุดเทส เพื่อไม่ให้พิมพ์ลงโปรแกรมของผู้ใช้
- ถ้า Windows ไม่ยอมให้หน้าต่างขึ้นด้านหน้าเอง ให้รอผู้ใช้คลิกได้นานสุด 15 วินาที

- [ ] **Step 1:** เพิ่มหน้าต่างใน DummyGame, build แล้วรัน Integration Test เดิม Expected: PASS
- [ ] **Step 2:** เขียนเทส Desktop ด้วย `profiles/dummy_target.json`, `WindowsHotkeyDevice` และ `HotkeyService` จริง
  - Borderless และ Fullscreen อย่างละ 20 ครั้ง: กด `NumPad1` แล้วนับถึง `Triggered` และคำสั่งเล่นเสียง ค่าสูงสุดต้องไม่เกิน 200 ms และ `damage 10` ยืนยันผลในเกม
  - DummyGame ตัวที่สองอยู่ด้านหน้า: กด `NumPad1` แล้ว cheat ของตัวแรกไม่เปลี่ยน และ `key_count` ของตัวที่สองเพิ่ม 1
  - กดค้าง 1 วินาที: สั่งครั้งเดียว
  - NumLock: ปิดแล้วสถานะเป็น `NumLockOff` ภายใน 2 วินาที เปิดแล้วกลับเป็น `Ready` คืนค่า NumLock เดิมใน `finally`
  - เล่นเสียงจริงทั้งสามแบบตามลำดับ On, Off, Error ห่างกัน 1 วินาที ให้ผู้ใช้ฟัง
  - `Shift+NumPad1`: จองตรงผ่าน device แล้วไม่ได้รับ `Pressed` เพื่อยืนยันเหตุผลที่แก้ PRD
- [ ] **Step 3:** ขอผู้ใช้ แล้วรัน `dotnet test SoloMod.slnx --filter "Category=Desktop"` Expected: PASS ถ้าเทส NumLock ไม่ผ่านเพราะ `GetKeyState` ไม่อัปเดตบน thread ของ device ให้อ่านจาก thread อายุสั้นแทน แล้วรันใหม่
- [ ] **Step 4:** เปลี่ยน `RegisterHotKey` ให้จองตลอดเวลาชั่วคราว แล้วรันเทส "ตัวที่สองอยู่ด้านหน้า" Expected: FAIL จากนั้นคืนโค้ด เพื่อพิสูจน์ว่าเทสจับได้จริง
- [ ] **Step 5:** รัน Unit และ Integration 3 รอบ Expected: PASS ทุกรอบ ไม่มี DummyGame ค้าง
- [ ] **Step 6:** อัปเดต `CLAUDE.md` (สถานะ, คำสั่งเทส Desktop, กฎ thread ของ device) และสถานะใน `PRD.md` แล้ว commit `test: verify hotkeys with real key presses`

---

## เกณฑ์จบ Phase 3

- [ ] Unit และ Integration ผ่าน 3 รอบติดกันโดยไม่ใช้ Admin และ Release build ไม่มี warning
- [ ] เทส Desktop ผ่านทั้ง Borderless และ Fullscreen ค่าสูงสุดไม่เกิน 200 ms และรายงานค่าที่วัดได้
- [ ] ผู้ใช้ฟังเสียงทั้งสามแบบแล้วแยกออก
- [ ] ค้น `WH_KEYBOARD`, `GetAsyncKeyState` และ `SendInput` ใน `src/SoloMod.Core` ไม่พบ

## ข้อจำกัดที่ยอมรับ

- ปุ่มที่จองจะไม่ถูกส่งต่อให้เกม ถ้าเกมใช้ปุ่มเดียวกันต้องเปลี่ยนปุ่มใน Profile
- เกมที่ปิด hotkey ของระบบผ่าน Raw Input (`RIDEV_NOHOTKEYS`) จะใช้ปุ่มไม่ได้ และโปรแกรมตรวจไม่พบ
- Fullscreen ในเทสเป็นของ D3D11 เกมจริงแต่ละเกมยังต้องลองหลัง Phase 4

## นอกแผนนี้

- **Phase 4:** แก้ปุ่มและแสดงคำเตือนใน UI, ใช้ค่าที่ผู้ใช้กรอกแทนค่าเริ่มต้นเมื่อกดปุ่มของ cheat แบบ `set` และ `freeze`, ปรับความดังเสียง
- **ข้อเล็กจากรีวิว Phase 2 ที่ผู้ใช้ให้เลื่อน:**
  - ค้นหา process ด้วย PID อย่างเดียว PRD FR-02 ให้ใช้เวลาเริ่มด้วย
  - Log ยังไม่บันทึกการสแกน pointer ที่สำเร็จ และการคืน patch ตอนจบ session
  - รายการเสียหนึ่งรายการใน `libraryfolders.vdf` ทำให้ library เสริมทั้งหมดหาย
  - `CancellationTokenSource` ของการยืนยันแต่ละครั้งไม่ถูกคืน
  - ก่อนทำ UI: connector แต่ละตัวค้นหา process แยกกัน และ handler ของ `StateChanged` ห้ามรอ `DisposeAsync`

## ความครอบคลุมของ PRD

| FR-04 | Task |
|---|---|
| `RegisterHotKey` + `MOD_NOREPEAT` | 3, 5 |
| จองเฉพาะ `Attached` และอยู่ด้านหน้า | 2, 3, 5 |
| ปุ่มที่รองรับ | 2 (รูปแบบปุ่มทำแล้วใน Phase 2) |
| เสียงแยกกันสามแบบ | 2, 4 |
| แจ้งปุ่มถูกจอง ปุ่มซ้ำ และ NumLock ปิด | 2, 3 (ข้อมูลพร้อม ส่วนการแสดงผลอยู่ Phase 4) |
| ภายใน 200 ms ใน Borderless และ Fullscreen | 1, 5 |
| ไม่ทำงานในโปรแกรมอื่น | 2, 5 |

## ข้อเล็กจากรีวิว Phase 3 ที่เลื่อนไว้

ให้ตัดสินใจตอนเขียนแผน Phase 4

- ปิด `GameConnector` โดยไม่ `Unwatch` ก่อน: ปุ่มยังถูกจองและสถานะยังเป็น `Ready` จนกว่าจะสลับหน้าต่าง
- สอง Profile ที่ใช้ `.exe` เดียวกัน: แสดง `Ready` ทั้งคู่ แต่ปุ่มของ Profile แรกเท่านั้นที่ทำงาน
- Freeze ที่ยังเขียนค่าไม่ได้: เล่นเสียง "เปิด" ทั้งที่ค่ายังไม่ถูกล็อก
- `HotkeyDesktopTests.DisposeAsync` หยุดที่ข้อผิดพลาดแรก ทำให้ device อาจค้างไปถึงเทสถัดไป
- UI ห้ามใช้ `Dispatcher.Invoke` ใน event ของ device ขณะที่ UI thread กำลังปิด device เพราะจะค้าง
