# Phase 1: Core Memory Engine + DummyGame Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** สร้าง `MyTrainer.Core` ที่อ่าน เขียน freeze patch และ restore หน่วยความจำของ DummyGame ได้อย่างปลอดภัย พร้อมเทสอัตโนมัติ

**Architecture:** `ProcessMemory` เป็นจุดเดียวที่แตะ Windows API และตรวจ `IWriteGate` ก่อนเขียนทุกครั้ง ส่วน resolver, scanner, patch และ freeze ทำงานผ่าน `IProcessMemory` จึงเทสด้วยของปลอมได้ `TrainerSession` ประกอบทุกส่วนและคุมลำดับการปิด

**Tech Stack:** .NET 10, C#, xUnit, C++17 (MSVC Build Tools 2022), build script แบบ `.cmd` เพราะ `.ps1` ติด execution policy ค่าเริ่มต้นของ Windows

**Spec:** `PRD.md` v1.1 (FR-03, SR-01 ถึง SR-04, NFR)

## Global Constraints

- Target `net10.0-windows`, `PlatformTarget` x64, SDK 10 ตรึงด้วย `global.json`
- `Nullable` เปิด, `TreatWarningsAsErrors` เปิด, `AllowUnsafeBlocks` เปิดเฉพาะ Core
- สิทธิ์ handle: `PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION | SYNCHRONIZE` เท่านั้น
- Freeze ทุก 50 ms, Guard ทุก 1 วินาที, ผล Guard หมดอายุที่ 2 วินาที
- Pointer ต่ำกว่า `0x10000` คือ null
- Pattern ต้องมี byte ที่ระบุค่าจริงอย่างน้อย 4 ตัว
- ตัวเลขใช้ `InvariantCulture`
- ไม่มี UI, Hotkey, Profile JSON, Steam scanner หรือ `aob_pointer` ใน Phase นี้
- เทสกับ DummyGame เท่านั้น และไม่ใช้สิทธิ์ Admin

## Review Focus

1. เกมปิดระหว่าง freeze หรือก่อน restore: จบด้วยสถานะ `TargetExited` ไม่แครช (Task 7, 8)
2. Journal เสียจากไฟดับ: เก็บไฟล์ไว้เป็น `.corrupt` แล้วทำงานต่อ โดยไม่เขียนลงเกม (Task 7)
3. PID ใน journal ถูกโปรแกรมอื่นนำไปใช้: ต้องไม่เขียนลง process นั้น (Task 7)
4. เครื่องตั้งภาษาที่ใช้ `,` เป็นทศนิยม: `"1.5"` ยังต้องเป็น 1.5 (Task 3)
5. เลือก process 32-bit: แจ้งว่าไม่รองรับ ไม่ใช่อ่าน pointer ผิดขนาด (Task 5)

## โครงไฟล์

| ไฟล์ | หน้าที่ |
|---|---|
| `global.json`, `Directory.Build.props`, `.gitignore`, `MyTrainer.slnx` | ตั้งค่า build |
| `scripts/build-dummygame.cmd` | หา MSVC ผ่าน `vswhere` แล้ว build |
| `src/DummyGame/main.cpp` | เกมจำลอง |
| `src/MyTrainer.Core/Memory/NativeMethods.cs` | P/Invoke ทั้งหมด |
| `src/MyTrainer.Core/Memory/IProcessMemory.cs` | interface, `ModuleInfo`, `MemoryRegion` |
| `src/MyTrainer.Core/Memory/ProcessMemory.cs` | อ่าน เขียน และข้อมูล process |
| `src/MyTrainer.Core/Memory/ThreadSuspender.cs` | พักและปล่อย thread |
| `src/MyTrainer.Core/Memory/GameValue.cs` | แปลงค่ากับ bytes |
| `src/MyTrainer.Core/Memory/PointerResolver.cs` | `PointerPath` และการเดิน chain |
| `src/MyTrainer.Core/Memory/AobPattern.cs`, `AobScanner.cs` | แปลงและค้นหา pattern |
| `src/MyTrainer.Core/Memory/PatchJournal.cs`, `PatchManager.cs`, `CrashRecovery.cs` | patch, restore, กู้คืน |
| `src/MyTrainer.Core/Memory/FreezeService.cs` | loop เขียนซ้ำ |
| `src/MyTrainer.Core/Memory/MemoryExceptions.cs` | exception ของ Core |
| `src/MyTrainer.Core/Safety/AntiCheatGuard.cs`, `AntiCheatMonitor.cs`, `IWriteGate.cs` | Guard |
| `src/MyTrainer.Core/Sessions/TrainerSession.cs` | ประกอบทุกส่วน |
| `src/MyTrainer.Tests/Fakes/`, `Harness/`, `Unit/`, `Integration/` | เทส |

---

### Task 0: เตรียมเครื่อง (ผู้ใช้รัน)

- [ ] **Step 1:** ติดตั้ง `Microsoft.DotNet.SDK.10`, `Git.Git` และ `Microsoft.VisualStudio.2022.BuildTools` พร้อม workload `Microsoft.VisualStudio.Workload.VCTools`
- [ ] **Step 2:** ตั้ง `git config --global user.name` และ `user.email`
- [ ] **Step 3:** เปิด terminal ใหม่ รัน `dotnet --list-sdks` และ `git --version`
  Expected: เห็น SDK `10.0.x` และเวอร์ชัน Git

---

### Task 1: Solution, DummyGame และ Test Harness

**Files:**
- Create: ไฟล์ตั้งค่า build ทั้งหมด, `scripts/build-dummygame.cmd`, `src/DummyGame/main.cpp`, โปรเจกต์ Core และ Tests
- Create: `src/MyTrainer.Tests/Harness/DummyGameProcess.cs`
- Test: `src/MyTrainer.Tests/Integration/DummyGameTests.cs`

**Interfaces — Produces:**

```csharp
public sealed class DummyGameProcess : IDisposable   // Dispose ปิดเฉพาะ process ที่ตัวเองเปิด
{
    public static DummyGameProcess Start();
    public int ProcessId { get; }
    public DummyInfo Info();
    public DummyStatus Status();
    public DummyStatus Send(string command);
    public void Exit();
}
public sealed record DummyInfo(int Pid, nuint ModuleBase, nuint WorldRva, nuint DamageRva, nuint[] DuplicateRvas);
public sealed record DummyStatus(bool Loaded, float Hp, int Gold, double Stamina, long Xp, byte Level, nuint StatsAddress, long HammerCount);
```

**สเปก DummyGame**

Layout ต้องตรึงด้วย `static_assert(offsetof(...))`

| Object | Offset | ข้อมูล | ค่าเริ่มต้น |
|---|---|---|---|
| global `g_world` | RVA จาก `info` | `World*` | |
| World | `0x10` | `Player*` | |
| Player | `0x48` | `Stats*` | |
| Stats | `0x20` | HP `float` | 100 |
| Stats | `0x24` | Gold `int32` | 500 |
| Stats | `0x28` | Stamina `double` | 50 |
| Stats | `0x30` | XP `int64` | 1000 |
| Stats | `0x38` | Level `byte` | 1 |

Machine code วางใน section `.stub` (`#pragma section(".stub", read, execute)`)

| Stub | Bytes | หน้าที่ |
|---|---|---|
| Damage (`Stats*` ใน RCX, `float` ใน XMM1) | `F3 0F 10 41 20 F3 0F 5C C1 F3 0F 11 41 20 C3` | HP ลดตามค่า คำสั่งเขียนเริ่มที่ offset 9 |
| Duplicate สองชุด | `48 B8 EF BE AD DE 0D F0 AD BA C3` | pattern ซ้ำ |

คำสั่งทาง stdin บรรทัดละคำสั่ง ตอบ JSON หนึ่งบรรทัดแล้ว flush ทุกครั้ง โดย address เป็น hex string

| คำสั่ง | ผล |
|---|---|
| `info` | ข้อมูลตาม `DummyInfo` |
| `status` | ข้อมูลตาม `DummyStatus` |
| `damage <float>` | เรียก Damage stub หนึ่งครั้ง |
| `spend <int>` | ลด Gold |
| `respawn` | จอง Player และ Stats ใหม่ก่อนคืนของเก่า เพื่อให้ address เปลี่ยนแน่นอน ค่ากลับเป็นค่าเริ่มต้น |
| `unload` / `load` | `g_world` เป็น null / สร้างใหม่ |
| `hammer start` / `hammer stop` | thread เบื้องหลังเรียก Damage ด้วย 0 ต่อเนื่อง และเพิ่ม `HammerCount` |
| `exit` หรือ stdin ปิด | จบ process |

คำสั่งผิดตอบ `{"error":"..."}` และไม่ปิดโปรแกรม

- [ ] **Step 1:** สร้าง solution กับโปรเจกต์ Core และ Tests, `global.json` (`10.0.100`, `rollForward: latestFeature`) และ `.gitignore` (`bin/`, `obj/`, `artifacts/`, `.vs/`)
- [ ] **Step 2:** เขียนเทส
  - `Status_AfterStart_ReturnsInitialValues`: ค่าตรงตารางทุกตัว
  - `Damage_ReducesHp`: `damage 10` แล้ว HP เป็น 90
  - `Respawn_ChangesStatsAddress`: address ต่างจากเดิม และ HP เป็น 100
  - `Unload_ReportsNotLoaded`: `Loaded` เป็น false
  - `Hammer_IncrementsCounter`: counter เพิ่มขึ้นหลัง start
- [ ] **Step 3:** รัน `dotnet test MyTrainer.slnx --filter "Category=Integration"`
  Expected: FAIL พร้อมข้อความให้รัน `scripts\build-dummygame.cmd` (ไม่ใช่ skip)
- [ ] **Step 4:** เขียน `main.cpp` และ build script โดยใช้ `cl /std:c++17 /EHsc /O2 /MT` กับ `/link /INCREMENTAL:NO /OPT:NOICF` เปิด ASLR ไว้ ผลลัพธ์อยู่ที่ `artifacts/dummygame/DummyGame.exe`
- [ ] **Step 5:** รัน `.\scripts\build-dummygame.cmd` แล้วรันเทสซ้ำ
  Expected: PASS 5 เทส และไม่มี DummyGame ค้าง
- [ ] **Step 6:** `git init`, commit `chore: scaffold solution and native DummyGame` รวม `PRD.md`, `CLAUDE.md` และ `docs/`

---

### Task 2: AobPattern

**Files:** Create `Memory/AobPattern.cs` · Test `Unit/AobPatternTests.cs`

**Interfaces — Produces:**

```csharp
public sealed class AobPattern
{
    public static AobPattern Parse(string text);              // FormatException ระบุตำแหน่ง token
    public int Length { get; }
    public IReadOnlyList<int> FindAll(ReadOnlySpan<byte> data, int maxMatches);
}
```

- [ ] **Step 1:** เขียนเทส
  - `Parse_Valid`: `"F3 0f ?? ? 11 41"` ได้ Length 6
  - `Parse_Invalid_Throws`: `""`, `"F3 0F 11"`, `"?? ?? ?? ??"`, `"F3 0F 11 4?"`, `"F3 0F 11 GG"`, `"F30F1141"`
  - `FindAll_MatchesWildcards`: `"AA BB ?? DD EE"` ใน `00 AA BB CC DD EE` ได้ `[1]`
  - `FindAll_AtStartAndEnd`: เจอทั้ง index 0 และตำแหน่งสุดท้าย
  - `FindAll_Overlapping`: `"AA AA AA AA"` ใน `AA` ห้าตัวได้ `[0, 1]`
  - `FindAll_DataShorterThanPattern`: ได้รายการว่าง
  - `FindAll_StopsAtMaxMatches`
- [ ] **Step 2:** รัน `dotnet test MyTrainer.slnx --filter "FullyQualifiedName~AobPatternTests"` Expected: FAIL เพราะไม่มี type
- [ ] **Step 3:** เขียน `AobPattern` โดยใช้ `IndexOf` หา byte จริงตัวแรกแล้วค่อยเทียบทั้ง pattern
- [ ] **Step 4:** รันซ้ำ Expected: PASS
- [ ] **Step 5:** Commit `feat: add AOB pattern parser and matcher`

---

### Task 3: GameValue และ PointerResolver

**Files:** Create `Memory/IProcessMemory.cs`, `GameValue.cs`, `PointerResolver.cs`, `Tests/Fakes/FakeProcessMemory.cs` · Test `Unit/GameValueTests.cs`, `Unit/PointerResolverTests.cs`

**Interfaces — Produces:**

```csharp
public interface IProcessMemory : IDisposable
{
    int ProcessId { get; }
    DateTime StartTimeUtc { get; }
    bool HasExited { get; }
    bool TryRead(nuint address, Span<byte> destination);
    bool TryWrite(nuint address, ReadOnlySpan<byte> source);  // WriteBlockedException เมื่อ gate ปิด
    void WriteCode(nuint address, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> replacement);
    IReadOnlyList<ModuleInfo> GetModules();                   // ว่างเมื่อ process ยังไม่พร้อม
    IReadOnlyList<MemoryRegion> GetRegions(nuint start, nuint size);
}
public sealed record ModuleInfo(string Name, nuint BaseAddress, nuint Size);
public readonly record struct MemoryRegion(nuint BaseAddress, nuint Size, uint Protect, bool IsReadable, bool IsExecutable);

public enum GameValueType { Byte, Int32, Int64, Float, Double }
public readonly record struct GameValue
{
    public GameValueType Type { get; }
    public static GameValue FromByte(byte v);      // และ FromInt32, FromInt64, FromFloat, FromDouble
    public static bool TryParse(GameValueType type, string text, out GameValue value);
    public static GameValue FromBytes(GameValueType type, ReadOnlySpan<byte> bytes);
    public static int SizeOf(GameValueType type);
    public byte[] ToBytes();
}

public sealed record PointerPath(string ModuleName, long BaseOffset, IReadOnlyList<long> Offsets);
public enum PointerStatus { Ok, NullPointer, Unreadable }
public readonly record struct PointerResolution(PointerStatus Status, nuint Address);
public static class PointerResolver
{
    public static PointerResolution Resolve(IProcessMemory memory, nuint moduleBase, PointerPath path);
}
```

- [ ] **Step 1:** เขียนเทส `GameValue`
  - Round-trip ค่าต่ำสุดและสูงสุดของทุกชนิด รวม `long.MaxValue` โดยไม่เสียความแม่นยำ
  - `TryParse` คืน false สำหรับ Byte `"256"`, Int32 `"2147483648"`, Float `"NaN"`, Double `"Infinity"`, Int32 `"1.5"`
  - ตั้ง `CurrentCulture` เป็น `de-DE` แล้ว Float `"1.5"` ได้ 1.5
- [ ] **Step 2:** เขียนเทส `PointerResolver` ด้วย `FakeProcessMemory`
  - Offsets `[0x10, 0x48, 0x20]` ได้ `Stats + 0x20` และอ่าน pointer ทั้งหมด 3 ครั้ง
  - Offsets ว่าง ได้ `moduleBase + BaseOffset` โดยไม่อ่าน
  - Offset ติดลบคำนวณถูก
  - Pointer กลางทางเป็น 0 หรือ `0xFFFF` ได้ `NullPointer`
  - อ่านไม่ได้ ได้ `Unreadable`
- [ ] **Step 3:** รันสองคลาสนี้ Expected: FAIL
- [ ] **Step 4:** เขียนตาม PRD FR-03.1
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: add typed values and pointer chain resolver`

---

### Task 4: AntiCheatGuard และ Monitor

ทำก่อน `ProcessMemory` เพื่อไม่ให้มีช่วงที่เขียนหน่วยความจำได้โดยไม่มี Guard

**Files:** Create `Safety/IWriteGate.cs`, `AntiCheatGuard.cs`, `AntiCheatMonitor.cs`, `Memory/MemoryExceptions.cs`, `Tests/Fakes/FakeProcessNameSource.cs` · Test `Unit/AntiCheatGuardTests.cs`, `Unit/AntiCheatMonitorTests.cs`

**Interfaces — Produces:**

```csharp
public enum GuardStatus { NotChecked, Allowed, Blocked, CheckFailed, Stale }
public sealed record GuardResult(GuardStatus Status, string? Detection);
public interface IWriteGate { void EnsureAllowed(); }         // WriteBlockedException
public interface IProcessNameSource { IReadOnlyList<string> GetProcessNames(); }
public sealed class SystemProcessNameSource : IProcessNameSource;
public sealed class AntiCheatGuard(IProcessNameSource source)
{
    public GuardResult Check(IReadOnlyList<string> targetModuleNames);
}
public sealed class AntiCheatMonitor : IWriteGate, IDisposable
{
    public AntiCheatMonitor(AntiCheatGuard guard, Func<IReadOnlyList<string>> targetModules, TimeProvider time);
    public GuardResult CheckNow();
    public void Start();                                      // ทุก 1 วินาที
    public event EventHandler<GuardResult>? Blocked;          // ยิงครั้งเดียว
}
public sealed class WriteBlockedException : Exception { public GuardStatus Status { get; } }
```

- [ ] **Step 1:** เขียนเทส Guard
  - Blocked: `EasyAntiCheat.exe`, `easyanticheat_eos.exe`, `BEService_x64.exe`, `vgc.exe`, `FACEITService.exe` และ module `BEClient_x64.dll`
  - Allowed: `vgcore.exe`, `explorer.exe`, `steam.exe`
  - Source โยน exception ได้ `CheckFailed`
- [ ] **Step 2:** เขียนเทส Monitor ด้วย `TimeProvider` ปลอมที่เขียนเองใน `Fakes/`
  - ยังไม่ตรวจ: `EnsureAllowed` โยนด้วย `NotChecked`
  - ผ่านแล้ว 1.9 วินาที: ผ่าน และที่ 2.1 วินาที: โยนด้วย `Stale`
  - พบแล้วหายไป: ยังคง `Blocked` และ event ยิงครั้งเดียว
  - `CheckFailed` แล้วตรวจรอบถัดไปผ่าน: กลับมาเขียนได้
- [ ] **Step 3:** รันสองคลาสนี้ Expected: FAIL
- [ ] **Step 4:** เขียนตาม PRD SR-01 โดยตัดนามสกุล `.exe`/`.dll` ก่อนเทียบ
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: add fail-closed anti-cheat guard`

---

### Task 5: ProcessMemory (อ่าน เขียนข้อมูล และข้อมูล process)

**Files:** Create `Memory/NativeMethods.cs`, `ProcessMemory.cs` · Test `Integration/ProcessMemoryTests.cs`

**Interfaces**
- Consumes: `IProcessMemory`, `IWriteGate`, `PointerResolver`, `DummyGameProcess`
- Produces:

```csharp
public sealed class ProcessMemory : IProcessMemory
{
    public static ProcessMemory Open(int processId, IWriteGate gate);
}
public sealed class ProcessAccessDeniedException : Exception;
public sealed class UnsupportedArchitectureException : Exception;
```

`WriteCode` โยน `NotSupportedException` จนถึง Task 6

- [ ] **Step 1:** เขียนเทส
  - `GetModules_ContainsMainModule`: base ตรงกับ `Info().ModuleBase`
  - `ReadWrite_AllTypes_ThroughPointerChain`: เขียน HP 77.5, Gold 1234, Stamina 12.25, XP `long.MaxValue`, Level 99 แล้ว `status` ตรงกัน
  - `Resolve_AfterRespawn_WritesNewObject`
  - `Resolve_AfterUnload_ReturnsNullPointer`
  - `TryRead_InvalidAddress_ReturnsFalse`: address `0x10000`
  - `TryWrite_GateClosed_ThrowsAndDoesNotWrite`: Gold ไม่เปลี่ยน
  - `AfterExit_HasExitedAndReadReturnsFalse`
  - `Open_X86Process_Throws`: ใช้ `C:\Windows\SysWOW64\cmd.exe` ที่เทสเปิดและปิดเอง
  - `Open_SystemProcess_ThrowsAccessDenied`: PID 4
- [ ] **Step 2:** รันคลาสนี้ Expected: FAIL
- [ ] **Step 3:** เขียน P/Invoke และ `ProcessMemory`
  - ตรวจสถาปัตยกรรมด้วย `IsWow64Process2`
  - เวลาเริ่มจาก `GetProcessTimes`
  - Module จาก `EnumProcessModulesEx` แบบ `LIST_MODULES_64BIT` โดย error 299 คืนรายการว่าง
  - อ่านหรือเขียนได้ไม่ครบถือว่าล้มเหลว
  - `GetRegions` ใช้ `VirtualQueryEx` คืนเฉพาะ `MEM_COMMIT` ตัดขอบตามช่วงที่ขอ และถือว่า `PAGE_GUARD`, `PAGE_NOACCESS` อ่านไม่ได้
- [ ] **Step 4:** รันซ้ำ Expected: PASS
- [ ] **Step 5:** Commit `feat: add process memory access`

---

### Task 6: AobScanner และ WriteCode

**Files:** Create `Memory/AobScanner.cs`, `ThreadSuspender.cs` · Modify `ProcessMemory.cs`, `NativeMethods.cs`, `MemoryExceptions.cs` · Test `Unit/AobScannerTests.cs`, `Integration/AobScannerTests.cs`, `Integration/WriteCodeTests.cs`

**Interfaces — Produces:**

```csharp
public static class AobScanner
{
    public static IReadOnlyList<nuint> Scan(IProcessMemory memory, ModuleInfo module, AobPattern pattern,
        int maxMatches, CancellationToken cancellationToken);
}
public sealed class CodeMismatchException : Exception;        // bytes จริงไม่ตรง expected
public sealed class CodeBusyException : Exception;            // มี thread อยู่กลางช่วง patch ตลอดการลอง
```

- [ ] **Step 1:** เขียน Unit Test ของ scanner ด้วย `FakeProcessMemory`
  - Pattern คร่อมขอบ chunk 1 MiB: เจอหนึ่งครั้ง ไม่ซ้ำ
  - Pattern คร่อมสอง region ที่ติดกันและรันได้ทั้งคู่: เจอ
  - Region ที่อ่านไม่ได้คั่นกลาง: ข้าม และยังเจอในส่วนถัดไป
  - Region ที่ไม่ executable: ไม่สแกน
  - Token ถูกยกเลิก: `OperationCanceledException`
- [ ] **Step 2:** เขียน Integration Test
  - `"F3 0F 10 41 ?? F3 0F 5C C1 F3 0F 11 41 ?? C3"` เจอหนึ่งจุดที่ `DamageRva`
  - `"48 B8 EF BE AD DE 0D F0 AD BA C3"` เจอสองจุดตรง `DuplicateRvas`
  - `"DE C0 AD DE 13 37 13 37 C0 FF EE"` เจอ 0 จุด
  - `WriteCode_NopsDamage`: เขียน `90` ห้าตัวที่ `DamageRva + 9` แล้ว `damage 10` HP ยังเป็น 100
  - `WriteCode_RestoresProtection`: `Protect` ของ region เท่าเดิม
  - `WriteCode_ExpectedMismatch`: โยน `CodeMismatchException` และ bytes ไม่เปลี่ยน
  - `WriteCode_GateClosed`: โยน `WriteBlockedException` และ bytes ไม่เปลี่ยน
  - `WriteCode_WhileHammering`: เปิด `hammer` แล้วสลับ patch/restore 500 รอบ เกมยังตอบและ `HammerCount` ยังเพิ่ม
- [ ] **Step 3:** รันเทสทั้งสามคลาส Expected: FAIL
- [ ] **Step 4:** เขียน `AobScanner` แบบ chunk 1 MiB เหลื่อม `Length - 1` รวม region ที่ติดกันก่อนสแกน
- [ ] **Step 5:** เขียน `WriteCode` ตามลำดับนี้
  1. `EnsureAllowed`
  2. พักทุก thread วน snapshot จนไม่พบ thread ใหม่ และเรียก `GetThreadContext` ทุกตัว
  3. ถ้ามี RIP อยู่ในช่วง `address < RIP < address + length` ให้ปล่อย รอ 1 ms แล้วลองใหม่ สูงสุด 20 ครั้ง
  4. เทียบ `expected`
  5. `VirtualProtectEx` เป็น `PAGE_EXECUTE_READWRITE`, เขียน, คืน protection, `FlushInstructionCache`
  6. ปล่อย thread ใน `finally`
- [ ] **Step 6:** รันซ้ำ Expected: PASS ทั้งหมด
- [ ] **Step 7:** Commit `feat: add AOB scanner and safe code writes`

---

### Task 7: Patch, Journal และ Crash Recovery

**Files:** Create `Memory/PatchJournal.cs`, `PatchManager.cs`, `CrashRecovery.cs` · Modify `MemoryExceptions.cs` · Test `Unit/PatchJournalTests.cs`, `Unit/PatchManagerTests.cs`, `Integration/PatchRestoreTests.cs`

**Interfaces — Produces:**

```csharp
public sealed record PatchSite(nuint Address, byte[] Original, byte[] Replacement);
public enum RestoreOutcome { Restored, AlreadyOriginal, Conflict, TargetExited, Blocked, NotApplied }
public sealed class PatchManager(IProcessMemory memory, PatchJournal journal)
{
    public void Apply(string cheatId, IReadOnlyList<PatchSite> sites);
    public RestoreOutcome Restore(string cheatId);
    public IReadOnlyDictionary<string, RestoreOutcome> RestoreAll();
}
public sealed record JournalEntry(int ProcessId, DateTime ProcessStartTimeUtc, string CheatId,
    ulong Address, string OriginalHex, string ReplacementHex);
public sealed class PatchJournal(string filePath)
{
    public IReadOnlyList<JournalEntry> Load();
    public void Add(IReadOnlyList<JournalEntry> entries);
    public void Remove(int processId, DateTime processStartTimeUtc, string cheatId);
}
public static class CrashRecovery
{
    // open คืน null เมื่อไม่มี process นั้นแล้ว ถ้าโยน ProcessAccessDeniedException ให้ผลเป็น Blocked และเก็บรายการไว้
    public static IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)> Recover(
        PatchJournal journal, Func<int, IProcessMemory?> open);
}
public sealed class PatchConflictException : Exception;
```

**ผลต่อ journal:** ลบรายการเมื่อ `Restored`, `AlreadyOriginal`, `Conflict`, `TargetExited` และเก็บไว้เมื่อ `Blocked` ถ้าหลายจุดได้ผลต่างกันให้รายงานตัวร้ายแรงสุดตามลำดับ `Blocked`, `TargetExited`, `Conflict`, `Restored`, `AlreadyOriginal`

- [ ] **Step 1:** เขียน Unit Test
  - Journal: round-trip ครบทุก field, ไม่มีไฟล์ได้รายการว่าง, JSON ขาดครึ่งถูกเปลี่ยนชื่อเป็น `.corrupt` และได้รายการว่าง
  - `Apply_WritesJournalBeforeCode`: ตรวจลำดับผ่านของปลอม
  - `Apply_JournalFails_DoesNotPatch`
  - `Apply_SecondSiteFails_RollsBackFirst` และ journal ว่าง
  - `Apply_Overlap_Throws`: ช่วง `[100,105)` กับ `[104,106)` ชนกัน แต่ `[100,105)` กับ `[105,107)` ไม่ชน
  - `Restore_ForeignBytes_ReturnsConflict` และไม่เขียน
  - `Recover_PidReused_DoesNotWrite`: เวลาเริ่มไม่ตรง ได้ `TargetExited`
  - `Recover_Blocked_KeepsEntry`
- [ ] **Step 2:** เขียน Integration Test
  - `PatchThenRestore_BytesAndBehaviourReturn`: bytes ตรงเดิม และ `damage 10` ลด HP ได้อีกครั้ง
  - `Restore_AfterExit_ReturnsTargetExited`
  - `Recover_AfterAbandonedSession_RestoresBytes`: patch แล้วทิ้ง manager โดยไม่ restore สร้างใหม่จาก journal เดิม (จำลองการถูก kill เพราะสถานะทั้งหมดอยู่บนดิสก์แล้ว)
- [ ] **Step 3:** รันเทสทั้งสามคลาส Expected: FAIL
- [ ] **Step 4:** เขียน journal แบบไฟล์ชั่วคราว → `Flush(true)` → `File.Move` ทับ จากนั้นเขียน manager และ recovery เทสใช้โฟลเดอร์ชั่วคราวเสมอ
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: add patch manager with crash recovery`

---

### Task 8: FreezeService

**Files:** Create `Memory/FreezeService.cs` · Test `Unit/FreezeServiceTests.cs`, `Integration/FreezeTests.cs`

**Interfaces — Produces:**

```csharp
public enum FreezeState { Active, NotReady, Blocked, TargetExited }
public sealed record FreezeEntry(string Id, nuint ModuleBase, PointerPath Path, GameValue Value);
public sealed class FreezeService : IAsyncDisposable
{
    public FreezeService(IProcessMemory memory, TimeSpan interval);
    public void AddOrUpdate(FreezeEntry entry);
    public bool Remove(string id);                            // คืนค่าแล้วต้องไม่มีการเขียนของ id นี้อีก
    public event Action<string, FreezeState>? StateChanged;   // เฉพาะเมื่อสถานะเปลี่ยน และยิงนอก lock
}
```

`WriteBlockedException` ที่เป็น `Blocked` หยุด loop ถาวร ส่วน `CheckFailed` และ `Stale` ข้ามรอบนั้นแล้วลองใหม่

- [ ] **Step 1:** เขียน Unit Test
  - `Remove_ThenNoMoreWrites`: สลับเพิ่ม/ลบ 200 รอบ จำนวนการเขียนหลัง `Remove` ไม่เพิ่ม
  - `Blocked_StopsLoop` และ `Stale_Resumes`
  - `OneEntryNotReady_OthersStillWritten`
- [ ] **Step 2:** เขียน Integration Test
  - `Freeze_RecoversWithin250ms`: freeze HP 100, `damage 30` แล้ว HP กลับเป็น 100 ใน 250 ms
  - `Freeze_FollowsRespawn`: freeze Gold 9999, `respawn` แล้ว Gold เป็น 9999 ใน 250 ms
  - `Freeze_UnloadThenLoad`: สถานะเป็น `NotReady` แล้วกลับเป็น `Active`
  - `StopFreeze_LeavesCurrentValue`: HP คงที่ และ `damage 10` ลดได้ (PRD D4)
  - `Exit_WhileFrozen_ReportsTargetExited`
  - `TenFreezes_CpuBelowTwoPercent`: วัด 5 วินาที ใช้ `ΔTotalProcessorTime / (เวลา × จำนวน logical core)` และไม่รันขนานกับเทสอื่น
- [ ] **Step 3:** รันเทสทั้งสองคลาส Expected: FAIL
- [ ] **Step 4:** เขียน loop เดียวด้วย `PeriodicTimer` โดยการเขียนและ `Remove` ใช้ lock เดียวกัน
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: add freeze service`

---

### Task 9: TrainerSession และเทสครบวงจร

**Files:** Create `Sessions/TrainerSession.cs` · Modify `MemoryExceptions.cs`, `CLAUDE.md` (สถานะ) · Test `Integration/TrainerSessionTests.cs`

**Interfaces — Produces:**

```csharp
public enum SessionState { Attaching, Attached, Blocked, Exited, Closed }
public sealed record AttachRequest(int ProcessId, string ModuleName, bool SinglePlayerConfirmed);
public sealed record SessionOptions(string JournalPath)
{
    public TimeSpan FreezeInterval { get; init; }             // ค่าเริ่มต้น 50 ms
    public TimeSpan ModuleTimeout { get; init; }              // ค่าเริ่มต้น 30 วินาที
    public IProcessNameSource ProcessNames { get; init; }     // ค่าเริ่มต้น SystemProcessNameSource
}
public sealed record PatchDefinition(string Id, string ModuleName, AobPattern Pattern, int ExpectedMatches,
    int PatchOffset, byte[] ExpectedBytes, byte[] PatchBytes);
public sealed class TrainerSession : IAsyncDisposable
{
    public static Task<TrainerSession> AttachAsync(AttachRequest request, SessionOptions options, CancellationToken ct);
    public SessionState State { get; }
    public event EventHandler<SessionState>? StateChanged;
    public Task EnablePatchAsync(PatchDefinition patch, CancellationToken ct);
    public RestoreOutcome DisablePatch(string id);
    public PointerStatus SetValue(PointerPath path, GameValue value);
    public (PointerStatus Status, GameValue? Value) ReadValue(PointerPath path, GameValueType type);
    public void StartFreeze(string id, PointerPath path, GameValue value);
    public bool StopFreeze(string id);
}
public sealed class ConsentRequiredException : Exception;
public sealed class ModuleNotFoundException : Exception;
public sealed class PatternMatchException : Exception { public int Expected { get; } public int Found { get; } }
```

- [ ] **Step 1:** เขียนเทส
  - `Attach_WithoutConsent_Throws` ก่อนเปิด handle
  - `Attach_AntiCheatRunning_Throws`: ใช้ `FakeProcessNameSource`
  - `Attach_UnknownModule_TimesOut`: timeout 500 ms ได้ `ModuleNotFoundException`
  - `EnablePatch_NoMatch` ได้ `Found = 0` และ `EnablePatch_TwoMatches` ที่คาดไว้ 1 ได้ `Found = 2`
  - `EnablePatch_ExpectedTwo_PatchesAndRestoresBoth`: แทน `C3` ที่ offset 10 ด้วย `CC` stub นี้ไม่ถูกเรียก จึงตรวจเฉพาะ bytes
  - `EnablePatch_WrongExpectedBytes_DoesNotPatch`
  - `Dispose_StopsFreezeAndRestoresPatches`: bytes ตรงเดิม, journal ว่าง, `damage 10` ลด HP
  - `AntiCheatAppearsLater_BlocksAllWrites`: เปิด patch และ freeze แล้วเพิ่ม `BEService.exe` ภายใน 2 วินาทีเป็น `Blocked`, bytes ยังเป็น patch, journal ยังมีรายการ
  - `GameExits_StateBecomesExited` ภายใน 2 วินาที
- [ ] **Step 2:** รันคลาสนี้ Expected: FAIL
- [ ] **Step 3:** เขียน `AttachAsync` ตามลำดับ: ตรวจการยืนยัน → Guard ตรวจ process → เปิด handle → รอ module ทุก 250 ms → Guard ตรวจพร้อม module → เริ่ม monitor → `Attached` ขั้นใดล้มเหลวต้องปิด handle
- [ ] **Step 4:** เขียน `DisposeAsync` ตามลำดับ: หยุด freeze → `RestoreAll` → หยุด monitor → ปิด handle เรียกซ้ำได้ เมื่อ monitor แจ้ง `Blocked` ให้หยุด freeze และปิด handle ทันทีโดยข้าม `RestoreAll` (เทสจึงต้องอ่าน bytes ผ่าน `ProcessMemory` ของตัวเอง)
- [ ] **Step 5:** รัน `dotnet test MyTrainer.slnx` ติดกัน 3 รอบ Expected: PASS ทุกรอบ และไม่มี DummyGame ค้าง
- [ ] **Step 6:** อัปเดตสถานะใน `CLAUDE.md` แล้ว commit `feat: add trainer session`

---

## เกณฑ์จบ Phase 1

- [ ] เทสทั้งหมดผ่าน 3 รอบติดกันโดยไม่ใช้ Admin
- [ ] `dotnet build MyTrainer.slnx -c Release` ไม่มี warning
- [ ] ค้น `WriteProcessMemory` ใน `src/MyTrainer.Core` พบเฉพาะ `NativeMethods.cs` และ `ProcessMemory.cs`
- [ ] ค้น `PROCESS_ALL_ACCESS` ใน `src/` ไม่พบ

## ความครอบคลุมของ PRD

| ข้อกำหนด | Task |
|---|---|
| FR-03.1 Pointer | 3, 5 |
| FR-03.2 Set / Freeze | 5, 8, 9 |
| FR-03.3 AOB Scan | 2, 6, 9 |
| FR-03.4 Patch / Restore | 6, 7, 9 |
| FR-03.5 กู้คืน | 7 (เรียกตอนเปิดแอปใน Phase 4) |
| SR-01, SR-03 Guard | 4, 5, 6, 9 |
| SR-02 ยืนยันเล่นคนเดียว | 9 |
| SR-04 Clean exit | 9 |
| NFR CPU, Culture | 8, 3 |
| NFR Log | Phase 2 เป็นต้นไป โดย Phase 1 ส่งข้อมูลผ่าน event และ exception |
