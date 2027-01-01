# Phase 2: Profiles, Steam และการเชื่อมต่อเกม Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** เพิ่มเกมได้ด้วยไฟล์ JSON อย่างเดียว โดยโปรแกรมหาเกมใน Steam ตรวจจับการเปิดเกม และสั่ง cheat ตาม Profile ได้

**Architecture:** `ProfileLoader` แปลง JSON เป็น model ที่ตรวจแล้วเท่านั้น `GameConnector` เฝ้า process และถือ `TrainerSession` หนึ่งตัวต่อเกม `CheatRunner` แปลง cheat ใน Profile เป็นคำสั่งของ session ส่วน `aob_pointer` ถูกแปลงเป็น `PointerPath` ตั้งแต่ตอนสแกน จึงใช้ engine ของ Phase 1 ต่อได้โดยไม่แก้

**Tech Stack:** .NET 10, C#, System.Text.Json, xUnit, C++17 + MASM (MSVC Build Tools 2022)

**Spec:** `PRD.md` v1.2 (FR-01, FR-02, FR-05, ข้อ 4, `aob_pointer` ใน FR-03, NFR เรื่อง Log)

## Global Constraints

- ข้อจำกัดทั้งหมดของ Phase 1 ยังมีผล รวมถึงกฎใน `CLAUDE.md`
- ไม่เพิ่ม NuGet package
- ค้นหา process ทุก 1 วินาที เป็น `Attached` ภายใน 3 วินาทีหลัง module พร้อมและผู้ใช้ยืนยัน กลับเป็น `Waiting` ภายใน 2 วินาทีหลังเกมปิด
- การยืนยันเล่นคนเดียวใช้ได้ครั้งเดียวต่อการ attach หนึ่งครั้ง ห้ามจำคำตอบ
- ข้อความผิดพลาดของ Profile ต้องมีชื่อไฟล์และ field เช่น `cheats[1].patch_bytes`
- Steam เป็นข้อมูลอ่านอย่างเดียว ห้ามเขียนไฟล์หรือ registry ของ Steam และห้ามเก็บ `LastOwner`
- ไม่มี UI, การจอง Hotkey จริง หรือการเปิดเกมใน Phase นี้
- เทสกับ DummyGame เท่านั้น

## Review Focus

1. Profile ที่บันทึกด้วย Notepad (UTF-8 มี BOM) มี comment หรือ comma ท้ายรายการ: ต้องโหลดได้ (Task 2)
2. เกมปิดระหว่างรอยืนยันหรือระหว่าง attach: กลับเป็น `Waiting` ไม่แครช (Task 6)
3. ปิดแล้วเปิดเกมใหม่เร็วกว่ารอบค้นหา: ต้องเป็นการเชื่อมต่อใหม่และถามยืนยันใหม่ (Task 6)
4. Library ของ Steam อยู่บนไดรฟ์ที่ถอดออก: เกมใน library อื่นยังแสดง (Task 3)
5. กด Reload ขณะคืนค่า patch ไม่สำเร็จ: เก็บ Profile เดิมไว้และบอกว่า cheat ไหนค้าง (Task 7)

## โครงไฟล์

| ไฟล์ | หน้าที่ |
|---|---|
| `src/SoloMod.Core/Hotkeys/Hotkey.cs` | อ่านชื่อปุ่ม เช่น `Ctrl+NumPad1` |
| `src/SoloMod.Core/Profiles/GameProfile.cs` | model ของเกมและ cheat ทุกชนิด |
| `src/SoloMod.Core/Profiles/ProfileParser.cs`, `FieldReader.cs` | แปลงและตรวจ JSON หนึ่งไฟล์ |
| `src/SoloMod.Core/Profiles/ProfileLoader.cs` | โหลดทั้งโฟลเดอร์ |
| `src/SoloMod.Core/Profiles/CheatRunner.cs` | สั่ง cheat ผ่าน session |
| `src/SoloMod.Core/Steam/VdfParser.cs`, `SteamLibraryScanner.cs` | อ่านข้อมูล Steam |
| `src/SoloMod.Core/Sessions/IProcessList.cs`, `GameConnector.cs` | เฝ้า process และสถานะการเชื่อมต่อ |
| `src/SoloMod.Core/Sessions/GameCatalog.cs` | รวม Profile, Steam และ process |
| `src/SoloMod.Core/Diagnostics/ActivityLog.cs` | Log สำหรับ UI |
| `src/DummyGame/stub.asm` | คำสั่งที่อ้าง `g_world` แบบ RIP-relative |
| `profiles/dummy_target.json` | Profile ของ DummyGame |

---

### Task 1: Hotkey, Model และ ProfileParser

**Files:** Create `Hotkeys/Hotkey.cs`, `Profiles/GameProfile.cs`, `FieldReader.cs`, `ProfileParser.cs` · Test `Unit/HotkeyTests.cs`, `Unit/ProfileParserTests.cs`

**Interfaces**
- Consumes: `AobPattern.Parse`, `GameValue.TryParse`, `PointerPath`, `PatchDefinition`
- Produces:

```csharp
[Flags] public enum HotkeyModifiers { None = 0, Alt = 1, Control = 2, Shift = 4 }   // ตรงกับ MOD_* ของ Windows
public readonly record struct Hotkey(HotkeyModifiers Modifiers, int VirtualKey)
{
    public static bool TryParse(string text, out Hotkey hotkey);
    public override string ToString();                                              // รูปแบบเดียวกับที่ TryParse รับ
}

public sealed record GameProfile(string GameId, string Title, string SteamAppId, string? GameVersion,
    string ProcessName, string DefaultModule, IReadOnlyList<Cheat> Cheats);
public abstract record Cheat(string Id, string Name, Hotkey? Hotkey);
public sealed record PatchCheat(string Id, string Name, Hotkey? Hotkey, PatchDefinition Patch) : Cheat(Id, Name, Hotkey);
public enum ValueMode { Set, Freeze }
public sealed record ValueRange(GameValue Default, GameValue Minimum, GameValue Maximum, GameValue? Step)
{
    public bool Contains(GameValue value);                                          // ชนิดไม่ตรง = false
}
public abstract record ValueCheat(string Id, string Name, Hotkey? Hotkey, ValueMode Mode, ValueRange Range) : Cheat(Id, Name, Hotkey);
public sealed record PointerCheat(string Id, string Name, Hotkey? Hotkey, ValueMode Mode, ValueRange Range,
    PointerPath Path) : ValueCheat(Id, Name, Hotkey, Mode, Range);
public sealed record AobPointerCheat(string Id, string Name, Hotkey? Hotkey, ValueMode Mode, ValueRange Range,
    AobPointerDefinition Pointer) : ValueCheat(Id, Name, Hotkey, Mode, Range);
public sealed record AobPointerDefinition(string ModuleName, AobPattern Pattern, int DisplacementOffset,
    int InstructionEnd, IReadOnlyList<long> Offsets);

public sealed record ProfileMessage(string FileName, string Field, string Text);
public sealed record ParsedProfile(GameProfile? Profile, IReadOnlyList<ProfileMessage> Errors,
    IReadOnlyList<ProfileMessage> Warnings);                                        // มี error แล้ว Profile เป็น null
public static class ProfileParser
{
    public static ParsedProfile Parse(string fileName, string json);
}
```

- [ ] **Step 1:** เขียนเทส Hotkey
  - รับ `F1`, `F11`, `NumPad0`, `numpad9`, `Ctrl+Shift+F5` และ round-trip ผ่าน `ToString`
  - ปฏิเสธ `F12`, `F13`, `A`, `Ctrl+`, `Ctrl+Ctrl+F1`, `F1+F2`, ข้อความว่าง
- [ ] **Step 2:** เขียนเทส Parser โดยใช้ JSON ตัวอย่างใน PRD ข้อ 4 เป็นฐานแล้วแก้ทีละจุด
  - ตัวอย่างใน PRD ได้ cheat 3 ชนิด ค่าทุก field ตรง และไม่มี error
  - Error ที่ field ถูกต้อง: `schema_version` เป็น 2, `architecture` เป็น `x86`, `game_id` ไม่ตรงชื่อไฟล์หรือมีตัวพิมพ์ใหญ่, `steam_app_id` เป็น `"12a"`, `cheats[1].id` ซ้ำ, `type` ไม่รู้จัก, field ที่สะกดผิด, ขาด field บังคับ, `pattern` ผิด
  - Error ของ patch: `expected_bytes` กับ `patch_bytes` ยาวไม่เท่ากัน, มี `??`, ยาว 65 bytes, `patch_offset` เป็น 4097, `expected_matches` เป็น 0 หรือ 17
  - Error ของ pointer: offset ไม่มี `0x`, `base_offset` ติดลบ, `default_value` เกิน `max`, `min` มากกว่า `max`, `value_type` เป็น `byte` แต่ค่าเป็น 256
  - Error ของ `aob_pointer`: `expected_matches` เป็น 2, `displacement_offset + 4` เกิน `instruction_end`, `instruction_end` เกินความยาว pattern
  - `int64` ค่า 9223372036854775807 ไม่เสียความแม่นยำ
  - ไม่มี `min`/`max` ได้ช่วงเต็มของชนิดข้อมูล
  - มีหลาย error ในไฟล์เดียว ต้องรายงานครบทุกตัว
  - Hotkey ซ้ำใน Profile เป็น warning ไม่ใช่ error
  - JSON เสีย: error เดียวที่บอกบรรทัด และไม่ throw
- [ ] **Step 3:** รัน `dotnet test SoloMod.slnx --filter "FullyQualifiedName~HotkeyTests|FullyQualifiedName~ProfileParserTests"` Expected: FAIL เพราะไม่มี type
- [ ] **Step 4:** เขียน `FieldReader` ครอบ `JsonElement` ที่จำ path, เก็บ error และรายงาน field ที่ไม่มีใครอ่าน แล้วเขียน `ProfileParser` บนตัวนี้ เปิดรับ comment กับ trailing comma และไม่รับ property ซ้ำ แปลงตัวเลขจาก raw text ด้วย `GameValue.TryParse`
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: add game profile parser`

---

### Task 2: ProfileLoader

**Files:** Create `Profiles/ProfileLoader.cs` · Test `Unit/ProfileLoaderTests.cs`

**Interfaces — Produces:**

```csharp
public sealed record LoadedProfiles(IReadOnlyList<GameProfile> Profiles, IReadOnlyList<ProfileMessage> Errors,
    IReadOnlyList<ProfileMessage> Warnings);
public sealed class ProfileLoader(string directory)
{
    public LoadedProfiles Load();                                                   // เรียงตาม Title
}
```

- [ ] **Step 1:** เขียนเทสด้วย `TempDirectory`
  - ไฟล์ดีหนึ่งไฟล์กับไฟล์เสียหนึ่งไฟล์: ได้ 1 profile และ error ระบุชื่อไฟล์ที่เสีย
  - ไฟล์ UTF-8 มี BOM, มี `//` comment และ comma ท้ายรายการ: โหลดได้
  - ไม่มีโฟลเดอร์: ได้รายการว่าง ไม่ throw
  - ไฟล์ที่ถูกโปรแกรมอื่นล็อก: เป็น error ของไฟล์นั้น ไฟล์อื่นยังโหลด
  - ไฟล์ใหญ่เกิน 1 MiB: เป็น error โดยไม่อ่านเนื้อหา
  - เพิ่มไฟล์แล้ว `Load` ซ้ำ: เห็นเกมใหม่
- [ ] **Step 2:** รันคลาสนี้ Expected: FAIL
- [ ] **Step 3:** เขียน loader อ่าน `*.json` ชั้นบนสุดด้วย `File.ReadAllText`
- [ ] **Step 4:** รันซ้ำ Expected: PASS
- [ ] **Step 5:** Commit `feat: load profiles from a folder`

---

### Task 3: Steam Library Scanner

**Files:** Create `Steam/VdfParser.cs`, `SteamLibraryScanner.cs` · Test `Unit/VdfParserTests.cs`, `Unit/SteamLibraryScannerTests.cs`

**Interfaces — Produces:**

```csharp
public sealed class VdfNode
{
    public string? Value { get; }                                                   // null เมื่อเป็นกลุ่ม
    public IReadOnlyDictionary<string, VdfNode> Children { get; }                   // ไม่สนตัวพิมพ์เล็กใหญ่
}
public static class VdfParser { public static VdfNode Parse(string text); }         // FormatException ระบุบรรทัด

public sealed record SteamGame(string AppId, string Name, string InstallDirectory, string BuildId);
public sealed record SteamScan(IReadOnlyList<SteamGame> Games, IReadOnlyList<string> Problems);
public static class SteamLibraryScanner
{
    public static string? FindSteamDirectory();                                     // HKCU\Software\Valve\Steam → SteamPath
    public static SteamScan Scan(string? steamDirectory);
}
```

- [ ] **Step 1:** เขียนเทส VDF: กลุ่มซ้อน, `\\` กับ `\"`, comment `//`, ค่าว่าง, key ซ้ำใช้ตัวหลัง, ปีกกาไม่ครบและเครื่องหมายคำพูดไม่ปิดต้องโยน `FormatException`
- [ ] **Step 2:** เขียนเทส Scanner ด้วยโครง Steam จำลองใน `TempDirectory`
  - สอง library ได้เกมจากทั้งคู่ และ path ติดตั้งเป็น `<library>\steamapps\common\<installdir>`
  - `libraryfolders.vdf` รูปแบบเก่า (`"1" "D:\\Games"`) ยังอ่านได้
  - โฟลเดอร์ Steam หลักถูกสแกนเสมอ และ library ที่ซ้ำกันไม่ทำให้เกมซ้ำ
  - Library ที่ไม่มีอยู่จริง: มีหนึ่ง problem และเกมจาก library อื่นยังอยู่
  - `appmanifest` เสียหนึ่งไฟล์: มีหนึ่ง problem เกมอื่นยังอยู่
  - `StateFlags` ไม่มีบิต 4 (กำลังดาวน์โหลด): ไม่ถือว่าติดตั้งแล้ว
  - `steamDirectory` เป็น null หรือไม่มี VDF: รายการว่างพร้อม problem ไม่ throw
- [ ] **Step 3:** รันสองคลาสนี้ Expected: FAIL
- [ ] **Step 4:** เขียน parser แบบไล่ token และ scanner ที่จับข้อผิดพลาดแยกต่อไฟล์
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: scan installed Steam games`

---

### Task 4: aob_pointer

**Files:** Create `src/DummyGame/stub.asm` · Modify `src/DummyGame/main.cpp`, `scripts/build-dummygame.cmd`, `Sessions/TrainerSession.cs`, `Memory/MemoryExceptions.cs` · Test `Unit/LocatePointerTests.cs`, `Integration/LocatePointerTests.cs`

**Interfaces — Produces:**

```csharp
// TrainerSession
public Task<PointerPath> LocatePointerAsync(AobPointerDefinition pointer, CancellationToken ct);
public sealed class PointerTargetException : Exception;                             // ตำแหน่งที่คำนวณได้อยู่นอก module
```

ผลลัพธ์คือ `PointerPath(ModuleName, match + InstructionEnd + disp32 - moduleBase, Offsets)`

**Stub:** `stub.asm` ใช้ `mov rax, [g_world]` เพื่อให้ linker เติม disp32 จริง ตามด้วย `test rax,rax`, `ret` และ bytes เครื่องหมาย `0F 1F 84 00 EF BE AD DE` ประกาศ `g_world` เป็น `extern "C"` และ build ด้วย `ml64 /c`

Pattern: `48 8B 05 ?? ?? ?? ?? 48 85 C0 C3 0F 1F 84 00 EF BE AD DE`, `displacement_offset` 3, `instruction_end` 7

- [ ] **Step 1:** เขียน Unit Test ด้วย `FakeProcessMemory`: displacement บวก, displacement ติดลบ, ปลายทางนอก module โยน `PointerTargetException`, pattern เจอ 2 จุดโยน `PatternMatchException`
- [ ] **Step 2:** เขียน Integration Test: `BaseOffset` เท่ากับ `Info().WorldRva`, ใช้ path ที่ได้ตั้ง Gold เป็น 4321 แล้ว `status` ตรง และยังถูกหลัง `respawn`
- [ ] **Step 3:** รันเทส Expected: FAIL
- [ ] **Step 4:** เพิ่ม stub, build DummyGame ใหม่ และเขียน `LocatePointerAsync` โดยใช้การสแกนร่วมกับ `EnablePatchAsync`
- [ ] **Step 5:** รันเทสทั้งชุด Expected: PASS รวมเทสเดิมของ Phase 1
- [ ] **Step 6:** Commit `feat: locate pointers by pattern`

---

### Task 5: CheatRunner และ ActivityLog

**Files:** Create `Profiles/CheatRunner.cs`, `Diagnostics/ActivityLog.cs` · Test `Unit/ActivityLogTests.cs`, `Integration/CheatRunnerTests.cs`

**Interfaces — Produces:**

```csharp
public enum LogLevel { Info, Warning, Error }
public sealed record LogEntry(DateTimeOffset Time, LogLevel Level, string Message);
public sealed class ActivityLog(TimeProvider time)
{
    public void Write(LogLevel level, string message);
    public IReadOnlyList<LogEntry> Entries { get; }                                 // 500 รายการล่าสุด
    public event Action<LogEntry>? Written;                                         // handler ที่ throw ไม่กระทบผู้เรียก
}

public sealed class CheatRunner(TrainerSession session, GameProfile profile, ActivityLog log)
{
    public IReadOnlyCollection<string> ActiveCheats { get; }                        // patch และ freeze ที่เปิดอยู่
    public Task<PointerStatus> SetAsync(string cheatId, GameValue value, CancellationToken ct);      // เฉพาะ mode set
    public Task EnableAsync(string cheatId, GameValue? value, CancellationToken ct); // patch หรือ freeze, null = ค่าเริ่มต้น
    public bool Disable(string cheatId);                                            // false = patch ยังค้าง
    public IReadOnlyList<string> DisableAll();                                      // cheat ที่ยังค้าง
}
```

- ค่านอก `ValueRange` โยน `ArgumentOutOfRangeException` ก่อนแตะเกม
- เรียก `EnableAsync` ซ้ำกับ freeze คือเปลี่ยนค่า ซ้ำกับ patch ไม่มีผล
- `aob_pointer` สแกนครั้งเดียวต่อ session แล้วเก็บ path ไว้

- [ ] **Step 1:** เขียนเทส Log: เก็บ 500 รายการล่าสุด, เขียนพร้อมกันหลาย thread ไม่หาย, handler ที่ throw ไม่กระทบ
- [ ] **Step 2:** เขียน Integration Test ด้วย Profile ที่สร้างจาก `Info()`
  - เปิดและปิด cheat ครบ 3 ชนิด แล้วผลใน `status` ตรง
  - `SetAsync` เกิน `max`: โยน และ Gold ไม่เปลี่ยน
  - `EnableAsync` กับ cheat แบบ `set` และ id ที่ไม่มี: โยน `ArgumentException`
  - Freeze เปลี่ยนค่าระหว่างทางได้
  - `DisableAll` แล้ว `ActiveCheats` ว่างและ `damage 10` ลด HP
  - ทุกการเปิด ปิด และความล้มเหลวมีใน Log
- [ ] **Step 3:** รันเทส Expected: FAIL
- [ ] **Step 4:** เขียนทั้งสองคลาส
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: run cheats from a profile`

---

### Task 6: GameConnector

**Files:** Create `Sessions/IProcessList.cs`, `GameConnector.cs`, `Tests/Fakes/FakeProcessList.cs` · Test `Unit/GameConnectorTests.cs`, `Integration/GameConnectorTests.cs`

**Interfaces — Produces:**

```csharp
public sealed record ProcessEntry(int Id, bool HasMainWindow);
public interface IProcessList { IReadOnlyList<ProcessEntry> Find(string processName); }
public sealed class SystemProcessList : IProcessList;

public enum ConnectionState { Waiting, AwaitingConfirmation, Attaching, Attached, Blocked, AccessDenied, Failed }
public sealed class GameConnector : IAsyncDisposable
{
    public GameConnector(GameProfile profile, SessionOptions options, IProcessList processes, ActivityLog log, TimeProvider time);
    public ConnectionState State { get; }
    public GameProfile Profile { get; }
    public CheatRunner? Cheats { get; }                                             // มีเฉพาะตอน Attached
    public event Action<ConnectionState>? StateChanged;
    public void Start();                                                            // ค้นหาทุก 1 วินาที
    public Task ConfirmSinglePlayerAsync(CancellationToken ct);                     // ทำงานเฉพาะ AwaitingConfirmation, Blocked, AccessDenied, Failed
    public Task<IReadOnlyList<string>> ReplaceProfileAsync(GameProfile profile);    // Task 7
}
```

Constructor แบบ internal รับฟังก์ชัน attach แทน `TrainerSession.AttachAsync` เพื่อเทส

**กติกาสถานะ**

| จาก | เหตุการณ์ | ไป |
|---|---|---|
| `Waiting` | พบ process | `AwaitingConfirmation` |
| `AwaitingConfirmation` | ผู้ใช้ยืนยัน | `Attaching` |
| `Attaching` | สำเร็จ / พบ Anti-Cheat / error 5 / อื่นๆ | `Attached` / `Blocked` / `AccessDenied` / `Failed` |
| `Attached` | พบ Anti-Cheat | `Blocked` |
| ทุกสถานะ | process หายหรือ PID เปลี่ยน | `Waiting` และลืมการยืนยัน |

ถ้ามีหลาย process ชื่อเดียวกัน เลือกตัวที่มีหน้าต่างหลักก่อน ถ้าไม่มีให้เลือก PID ต่ำสุด และไม่ย้ายตัวตราบใดที่ตัวที่เลือกยังอยู่

- [ ] **Step 1:** เขียน Unit Test ด้วย `FakeProcessList` และ `FakeTimeProvider`
  - ทุกแถวในตารางสถานะ
  - `ConfirmSinglePlayerAsync` ตอน `Waiting` โยน `InvalidOperationException`
  - Process หายระหว่าง attach ที่ยังไม่เสร็จ: ยกเลิก attach และเป็น `Waiting`
  - PID เปลี่ยนในรอบเดียว: session เดิมถูกปิด และเป็น `AwaitingConfirmation` ไม่ใช่ `Attached`
  - หลาย process: เลือกตัวที่มีหน้าต่าง
  - `IProcessList` โยน exception หนึ่งรอบ: บันทึก Log แล้วรอบถัดไปทำงานต่อ
- [ ] **Step 2:** เขียน Integration Test กับ DummyGame: เปิดเกมแล้วยืนยัน เป็น `Attached` ใน 3 วินาที, ปิดเกมแล้วเป็น `Waiting` ใน 2 วินาที, เปิดใหม่แล้วต้องยืนยันอีกครั้ง
- [ ] **Step 3:** รันเทส Expected: FAIL
- [ ] **Step 4:** เขียน connector โดยมี loop เดียวเป็นผู้เปลี่ยนสถานะ และยิง event นอก lock
- [ ] **Step 5:** รันซ้ำ Expected: PASS
- [ ] **Step 6:** Commit `feat: connect to games automatically`

---

### Task 7: Catalog, Reload และ Profile ของ DummyGame

**Files:** Create `Sessions/GameCatalog.cs`, `profiles/dummy_target.json` · Modify `GameConnector.cs`, `CLAUDE.md` · Test `Unit/GameCatalogTests.cs`, `Integration/ProfileEndToEndTests.cs`

**Interfaces — Produces:**

```csharp
public enum InstallStatus { NotInstalled, Installed, Running }
public sealed record CatalogEntry(GameProfile Profile, InstallStatus Status, string? InstalledVersion, bool VersionMatches);
public static class GameCatalog
{
    public static IReadOnlyList<CatalogEntry> Build(IReadOnlyList<GameProfile> profiles, SteamScan steam, IProcessList processes);
}
```

- `VersionMatches` เป็น true เมื่อ Profile ไม่ระบุ `game_version` หรือไม่รู้เวอร์ชันที่ติดตั้ง
- Process ที่รันอยู่ถือเป็น `Running` แม้ไม่พบใน Steam
- `ReplaceProfileAsync` ปิด cheat ทั้งหมดก่อน ถ้ามี patch ค้างให้เก็บ Profile เดิมและคืนรายชื่อ ถ้า `process_name` เปลี่ยนให้ปิด session และเริ่มที่ `Waiting`
- `dummy_target.json` ใช้ `steam_app_id` เป็น `"0"`, `aob_patch` สำหรับ HP และ `aob_pointer` สำหรับ Gold (`set`) กับ Stamina (`freeze`) จึงไม่ผูกกับ RVA ของแต่ละ build

- [ ] **Step 1:** เขียนเทส Catalog: ครบ 3 สถานะ, เวอร์ชันตรง ไม่ตรง และไม่ทราบ
- [ ] **Step 2:** เขียนเทส Reload
  - ค่าใหม่มีผลโดยไม่ต้อง attach ใหม่ และ cheat เดิมถูกปิดก่อน
  - Patch คืนไม่ได้ (ใช้ `FakeProcessMemory.BusyCode`): คืนรายชื่อ และ `Profile` ยังเป็นตัวเดิม
- [ ] **Step 3:** เขียนเทสครบวงจร: โหลด `profiles/dummy_target.json` จริงจาก repo → connector → ยืนยัน → เปิดทุก cheat → ตรวจ `status` → ปิดทุกตัว → `damage 10` ลด HP
- [ ] **Step 4:** รันเทส Expected: FAIL
- [ ] **Step 5:** เขียน catalog, `ReplaceProfileAsync` และ Profile
- [ ] **Step 6:** รันเทสทั้งชุด 3 รอบ Expected: PASS ทุกรอบ ไม่มี DummyGame ค้าง
- [ ] **Step 7:** อัปเดตสถานะใน `CLAUDE.md` แล้ว commit `feat: add game catalog and dummy profile`

---

## เกณฑ์จบ Phase 2

- [ ] เทสทั้งหมดผ่าน 3 รอบติดกันโดยไม่ใช้ Admin และ Release build ไม่มี warning
- [ ] แก้ค่าใน `dummy_target.json` แล้วโหลดใหม่มีผล โดยไม่แก้โค้ด
- [ ] รัน `SteamLibraryScanner` กับ Steam จริงบนเครื่องพัฒนาแบบอ่านอย่างเดียว แล้วพบเกมที่ติดตั้ง
- [ ] ค้น `LastOwner` ใน `src/SoloMod.Core` ไม่พบ

## นอกแผนนี้

- ข้อที่เลื่อนจากรีวิว Phase 1: ข้อความ Conflict ตอนเกมกำลังปิด และสถานะ freeze ที่ยังเป็น `Active` เมื่อ Guard ตรวจไม่สำเร็จ ต้องแก้ก่อน Phase 4
- การจอง Hotkey และเสียง (Phase 3), UI, เปิดเกม และขอ Admin (Phase 4)

## ความครอบคลุมของ PRD

| ข้อกำหนด | Task |
|---|---|
| FR-01 Steam Library | 3, 7 |
| FR-02 Process Attachment | 6 |
| FR-05 Profile Loader | 1, 2, 7 |
| ข้อ 4 Schema v1 | 1 |
| `aob_pointer` | 1, 4, 5 |
| D5 / SR-02 ยืนยันทุกครั้ง | 6 |
| NFR Log | 5, 6 |
