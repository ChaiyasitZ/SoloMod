# PRD: Personal Steam Game Trainer

| | |
|---|---|
| ชื่อโปรเจกต์ | SoloMod |
| เวอร์ชันเอกสาร | 1.3 (2027-01-01) |
| สถานะ | Phase 1 ถึง 4 เสร็จ |

## 1. ภาพรวม

Desktop app บน Windows x64 สำหรับเปิด-ปิดฟังก์ชันโกงในเกม **เล่นคนเดียว** บน Steam หน้าตาและการใช้งานคล้าย WeMod ใช้ส่วนตัว ทำงานในเครื่องทั้งหมด ไม่มี Login, Subscription หรือ Cloud

ตัวโปรแกรม (Trainer Shell) แยกจากข้อมูลของแต่ละเกม (Game Profile `.json`) การเพิ่มเกมใหม่คือการเพิ่มไฟล์ JSON โดยไม่ต้อง compile ใหม่

### 1.1 ขอบเขต MVP

- ตรวจจับเกม Steam ที่ติดตั้งและสถานะการเปิดเกม
- โหลดรายการ cheat จาก Profile JSON
- แก้ค่าผ่าน Pointer Chain, Freeze ค่า และ Patch โค้ดผ่าน AOB Scan
- เปิด-ปิดด้วย Global Hotkey ขณะอยู่ในเกม

### 1.2 นอกขอบเขต

- เกม 32-bit (ตรวจพบแล้วต้องแจ้งว่าไม่รองรับ ไม่ใช่ทำงานผิดเงียบๆ)
- การใช้งานในเกมออนไลน์หรือ multiplayer ทุกรูปแบบ
- การหลบ ปิด หรือซ่อนตัวจาก Anti-Cheat
- Code cave / code injection, การสแกนโค้ด JIT นอก module (เช่น Unity Mono) และ Plugin เฉพาะเอนจิน (พิจารณาหลัง MVP)

### 1.3 การตัดสินใจที่ล็อกแล้ว

| # | เรื่อง | ข้อสรุป | เหตุผล |
|---|---|---|---|
| D1 | Runtime | .NET 10 LTS | .NET 8 หมดซัพพอร์ต 2026-11-10 ส่วน .NET 10 ถึง 2028-11-14 |
| D2 | DummyGame | C++ native x64 | โค้ด C# ปกติถูก JIT ไปนอก module และ GC ย้าย object ได้ |
| D3 | สิทธิ์ | รันแบบปกติ ขอ Admin เฉพาะเมื่อเปิด handle แล้วถูกปฏิเสธ | เกมส่วนใหญ่ไม่ได้รันเป็น Admin |
| D4 | ปิด cheat แบบแก้ค่า | หยุด freeze แล้วปล่อยค่าปัจจุบันไว้ คืนเฉพาะ code patch | การคืนค่าเก่าอาจทับความคืบหน้าในเกม |
| D5 | กันใช้ออนไลน์ | บล็อกเมื่อพบ Anti-Cheat และให้ยืนยันว่าเล่นคนเดียวทุกครั้งที่ attach | เกมที่เล่นออนไลน์ได้อาจไม่มี Anti-Cheat ให้ตรวจพบ |
| D6 | Hotkey | `RegisterHotKey` ไม่ใช้ low-level hook | ไม่ต้องดักทุกปุ่มที่ผู้ใช้กด |

## 2. Tech Stack

- **Core / UI:** C#, `net10.0-windows`, x64 เท่านั้น
- **UI:** WPF + MVVM, ธีม Dark ด้วย `WPF-UI`
- **OS layer:** P/Invoke ไปยัง `kernel32.dll`, `user32.dll`
- **ข้อมูล:** `System.Text.Json`
- **ทดสอบ:** xUnit และ DummyGame (C++ / MSVC)

## 3. Functional Requirements

### FR-01 Steam Library Scanner

อ่าน `HKCU\Software\Valve\Steam`, `libraryfolders.vdf` และ `appmanifest_*.acf` จากทุก library แล้วจับคู่กับ Profile ด้วย `steam_app_id`

**เกณฑ์ผ่าน**
- แสดงเกมที่มี Profile พร้อมสถานะ Not installed / Installed / Running
- ไม่มี Steam, ไฟล์ VDF เสีย หรือ library อยู่บนไดรฟ์ที่ถอดออก แล้วแอปไม่แครช และแสดงสาเหตุใน Log

### FR-02 Process Attachment

ค้นหา process ทุก 1 วินาที และทำงานตามสถานะนี้

`Waiting → AwaitingConfirmation → Attaching → Attached → Waiting`

- `AwaitingConfirmation` คือพบเกมแล้ว รอผู้ใช้ยืนยันว่าเล่นคนเดียว (SR-02)
- ระหว่าง attach หรือหลังจากนั้นอาจเป็น `Blocked` (พบ Anti-Cheat), `AccessDenied` (ต้องใช้ Admin) หรือ `Failed`
- เกมปิดหรือ PID เปลี่ยน ให้กลับเป็น `Waiting` และต้องยืนยันใหม่

- `Attaching` คือพบ process แล้วแต่ module ยังไม่พร้อม ให้ลองใหม่ทุก 250 ms นานสุด 30 วินาที
- ขอสิทธิ์ handle เฉพาะ `PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION | SYNCHRONIZE` ห้ามใช้ `PROCESS_ALL_ACCESS`
- ระบุตัว process ด้วย PID **และ** เวลาเริ่ม เพราะ Windows นำ PID กลับมาใช้ซ้ำ
- สอง Profile ใช้ `process_name` เดียวกันได้ แต่ process หนึ่งเชื่อมต่อได้ทีละ Profile เดียว
- คำยืนยันเล่นคนเดียวผูกกับ PID ที่ผู้ใช้เห็นตอนถูกถาม ถ้าเกมเปิดใหม่แล้วต้องถามใหม่
- ถูกปฏิเสธสิทธิ์ (error 5) ให้เสนอเปิดแอปใหม่แบบ Admin โดยไม่ทำเองอัตโนมัติ

**เกณฑ์ผ่าน**
- เป็น `Attached` ภายใน 3 วินาทีหลัง module หลักพร้อมและผู้ใช้ยืนยันเล่นคนเดียว
- กลับเป็น `Waiting` ภายใน 2 วินาทีหลังเกมปิด

### FR-03 Memory Engine

#### FR-03.1 Pointer Chain

นิยามการคำนวณ (ลำดับ offset เรียงจาก base ออกไป **กลับด้านกับที่ Cheat Engine แสดง**)

1. ถ้า `offsets` ว่าง address คือ `module_base + base_offset`
2. ถ้าไม่ว่าง ให้ `p = read_ptr(module_base + base_offset)`
3. สำหรับ offset ทุกตัว **ยกเว้นตัวสุดท้าย** ให้ `p = read_ptr(p + offset)`
4. address คือ `p + offset ตัวสุดท้าย` โดยไม่ dereference

- ชนิดค่า: `byte`, `int32`, `int64`, `float`, `double`
- Pointer ที่ต่ำกว่า `0x10000` ถือเป็น null ให้คืนสถานะ Not ready โดยไม่เขียนและไม่ throw

#### FR-03.2 Set และ Freeze

- `set` เขียนครั้งเดียว ใน UI เป็นปุ่ม
- `freeze` เขียนซ้ำ ใน UI เป็นสวิตช์ ใช้ loop เดียวร่วมกันทุก cheat รอบละ 50 ms (ช่วงที่ยอมรับได้ 50–100 ms) ถ้า Guard ตรวจไม่สำเร็จชั่วคราวให้หยุดเขียนและแสดงสถานะ "หยุดชั่วคราว" จนกว่าจะตรวจผ่าน
- Resolve chain ใหม่ทุกรอบ
- หลังสั่งปิดสำเร็จ ต้องไม่มีการเขียนของ cheat นั้นอีก
- ข้อจำกัดที่ยอมรับ: กันดาเมจที่ตายในครั้งเดียวระหว่างรอบเขียนไม่ได้

#### FR-03.3 AOB Scan

- Pattern เป็น hex 2 หลักคั่นด้วยช่องว่าง Wildcard คือ `??` หรือ `?` ไม่รองรับ wildcard ครึ่ง byte เช่น `4?`
- ต้องมี byte ที่ระบุค่าจริงอย่างน้อย 4 ตัว
- สแกนเฉพาะหน้าหน่วยความจำที่รันได้ของ module ที่ระบุ และต้องเจอ pattern ที่คร่อมขอบ chunk
- จำนวนที่เจอต้องเท่ากับ `expected_matches` พอดี มิฉะนั้นปฏิเสธและแจ้งจำนวนที่เจอ

#### FR-03.4 Patch และ Restore

- ก่อนเขียนต้องเทียบ bytes จริงกับ `expected_bytes` ไม่ตรงให้ปฏิเสธ
- พัก thread ของเกมระหว่างเขียน และห้ามเขียนถ้ามี thread กำลังอยู่กลางช่วงที่จะ patch
- หลังเขียนต้องคืน page protection เดิม, เรียก `FlushInstructionCache` และปล่อย thread เสมอ แม้เกิดข้อผิดพลาด
- ถ้า cheat มีหลายจุด ต้องสำเร็จทั้งหมดหรือย้อนกลับทั้งหมด
- ปฏิเสธ patch ที่ทับช่วงกับ cheat อื่นที่เปิดอยู่
- Restore เฉพาะเมื่อ bytes ปัจจุบันยังเป็น patch ของเรา ถ้าไม่ใช่ให้แจ้ง Conflict และไม่เขียน ถ้าเกมกำลังปิดให้แจ้งว่าเกมปิดแล้ว ไม่ใช่ Conflict

#### FR-03.5 กู้คืนหลัง Trainer แครช

- บันทึก PID, เวลาเริ่ม process, address, bytes เดิม และ bytes ใหม่ ลง `%LOCALAPPDATA%\SoloMod\patch-journal.json` **ก่อน** patch
- เมื่อเปิดแอปใหม่ ถ้า process เดิมยังอยู่ให้คืน bytes ตามกติกา FR-03.4 ถ้าไม่อยู่แล้วให้ลบรายการทิ้ง

**เกณฑ์ผ่านของ FR-03**
- แก้และล็อกค่าได้ครบทุกชนิด รวมถึงหลัง object ถูกสร้างใหม่
- ปิด patch แล้ว bytes และ page protection ตรงกับก่อนเปิดทุก byte

### FR-04 Global Hotkeys

- ใช้ `RegisterHotKey` พร้อม `MOD_NOREPEAT`
- จองปุ่มเฉพาะเมื่อ `Attached` และหน้าต่างเกมอยู่ด้านหน้า คืนปุ่มทันทีเมื่อสลับออก
- รองรับ `F1`–`F11`, `NumPad0`–`NumPad9` และใช้ร่วมกับ `Ctrl`, `Alt`, `Shift` ได้ ยกเว้น `Shift` กับ NumPad เพราะ Windows เปลี่ยนเป็นปุ่มอื่นเมื่อ NumLock เปิด ให้แจ้งเตือนและไม่ผูกปุ่มนั้น ไม่รองรับ `F12` เพราะ Windows สงวนให้ debugger
- มีเสียงเปิด ปิด และผิดพลาด แยกกัน
- กดปุ่มของ `freeze` ขณะอ่านค่าไม่ได้ ให้เล่นเสียงผิดพลาดและไม่เปิด เพราะระหว่างเล่นเต็มจอผู้ใช้ได้ยินแต่เสียง
- ปุ่มที่โปรแกรมอื่นจองไว้ ปุ่มซ้ำใน Profile และกรณี NumLock ปิด ต้องแจ้งใน UI

**เกณฑ์ผ่าน**
- กดในเกมแบบ Borderless และ Fullscreen แล้วสถานะเปลี่ยนพร้อมเสียงภายใน 200 ms
- กดปุ่มเดียวกันในโปรแกรมอื่นแล้ว cheat ไม่ทำงาน

### FR-05 JSON Profile Loader

- โหลดทุกไฟล์ใน `profiles/` และตรวจตามข้อ 4
- ไฟล์ที่ผิดหนึ่งไฟล์ต้องไม่ทำให้ไฟล์อื่นโหลดไม่ได้ ข้อความผิดพลาดต้องบอกชื่อไฟล์และ field
- กด Reload ขณะมี cheat เปิดอยู่ ให้ปิดและคืนค่า cheat ทั้งหมดก่อน

**เกณฑ์ผ่าน:** เพิ่มไฟล์ใหม่ กด Reload แล้วใช้ได้โดยไม่ต้อง compile

### FR-06 WeMod-style UI

- Sidebar รายชื่อเกม และ Main Panel ที่มีปุ่ม Play, สถานะ, รายการ cheat, ช่องกรอกค่า/Slider, ตั้ง Hotkey และ Log
- ปุ่มและค่าที่ผู้ใช้ตั้งเองเก็บใน `%LOCALAPPDATA%\SoloMod\settings.json` แยกจาก Profile และใช้แทนค่าของ Profile ทั้งในหน้าจอและเมื่อกด Hotkey
- ก่อน attach ทุกครั้งต้องให้ยืนยันว่า "เล่นคนเดียวและไม่ได้เชื่อมต่อออนไลน์" โดยไม่มีตัวเลือกให้จำคำตอบ
- ปุ่ม Play ต้องไม่ทำให้เกมได้สิทธิ์ Admin แม้ตัวแอปรันเป็น Admin
- เปิดแอปได้ทีละหนึ่งตัว ตัวที่สองนำหน้าต่างเดิมขึ้นมาแล้วจบเอง
- ปิดแอปแล้วต้องคืนค่าเกมก่อนจบ ถ้าคืนไม่ครบให้บอกชื่อ cheat ที่โค้ดยังอยู่ในเกม และแนะนำให้ปิดเกม
- ข้อผิดพลาดที่ไม่คาดคิดบันทึกใน `%LOCALAPPDATA%\SoloMod\crash.txt` เท่านั้น ไม่ส่งไปที่อื่น

**เกณฑ์ผ่าน:** UI ไม่ค้างระหว่าง Scan หรือ Freeze 10 รายการ

## 4. Game Profile Schema v1

ไฟล์ `profiles/{game_id}.json`

```json
{
  "schema_version": 1,
  "game_id": "example_game",
  "title": "Example Single-Player Game",
  "steam_app_id": "123456",
  "game_version": "9876543",
  "architecture": "x64",
  "process_name": "GameName-Win64-Shipping.exe",
  "default_module": "GameName-Win64-Shipping.exe",
  "cheats": [
    {
      "id": "unlimited_health",
      "name": "Unlimited Health",
      "type": "aob_patch",
      "hotkey": "NumPad1",
      "pattern": "F3 0F 11 43 10 48 8B ?? ?? ?? ?? ??",
      "expected_matches": 1,
      "patch_offset": 0,
      "expected_bytes": "F3 0F 11 43 10",
      "patch_bytes": "90 90 90 90 90"
    },
    {
      "id": "set_gold",
      "name": "Edit Gold",
      "type": "pointer_write",
      "mode": "set",
      "hotkey": "NumPad2",
      "value_type": "int32",
      "base_offset": "0x01A2B3C0",
      "offsets": ["0x10", "0x48", "0x120"],
      "default_value": 99999,
      "min": 0,
      "max": 9999999,
      "step": 100
    },
    {
      "id": "freeze_stamina",
      "name": "Freeze Stamina",
      "type": "aob_pointer",
      "mode": "freeze",
      "value_type": "float",
      "pattern": "48 8B 05 ?? ?? ?? ?? 48 85 C0",
      "expected_matches": 1,
      "displacement_offset": 3,
      "instruction_end": 7,
      "offsets": ["0x10", "0x50"],
      "default_value": 100.0,
      "min": 0,
      "max": 100,
      "step": 1
    }
  ]
}
```

### 4.1 กติการะดับเกม

| Field | จำเป็น | กติกา |
|---|---|---|
| `schema_version` | ใช่ | ต้องเป็น `1` |
| `game_id` | ใช่ | `a-z`, `0-9`, `_` ไม่ซ้ำ และตรงกับชื่อไฟล์ |
| `steam_app_id` | ใช่ | string ตัวเลข |
| `game_version` | ไม่ | Steam `buildid` ที่ทดสอบแล้ว ไม่ตรงให้เตือน แต่ไม่บล็อก |
| `architecture` | ใช่ | MVP รับเฉพาะ `x64` |
| `process_name` | ใช่ | process ของเกมจริง ไม่ใช่ launcher |
| `default_module` | ใช่ | module ที่ใช้เมื่อ cheat ไม่ระบุ `module` |

### 4.2 กติการะดับ cheat

| Field | ใช้กับ | กติกา |
|---|---|---|
| `id` | ทุกชนิด | จำเป็น ไม่ซ้ำในไฟล์ |
| `hotkey` | ทุกชนิด | ไม่บังคับ ตาม FR-04 |
| `module` | ทุกชนิด | ไม่บังคับ |
| `expected_matches` | AOB | 1–16 ค่าเริ่มต้น 1 โดย `aob_pointer` ต้องเป็น 1 |
| `patch_offset` | `aob_patch` | นับจากต้น pattern ช่วง -4096 ถึง 4096 |
| `expected_bytes`, `patch_bytes` | `aob_patch` | จำเป็น ยาวเท่ากัน 1–64 bytes ห้ามมี wildcard |
| `mode` | pointer | `set` หรือ `freeze` |
| `base_offset`, `offsets` | pointer | hex string นำหน้าด้วย `0x` offset ติดลบเขียน `-0x10` |
| `default_value` | pointer | จำเป็น |
| `min`, `max`, `step` | pointer | ไม่บังคับ ถ้าไม่ระบุใช้ช่วงเต็มของ `value_type` โดย `min ≤ default_value ≤ max` |

สำหรับ `aob_pointer` ตำแหน่ง pointer คือ `match + instruction_end + int32(match + displacement_offset)` ซึ่งใช้แทน `module_base + base_offset` ใน FR-03.1

Field ที่ไม่รู้จักให้แจ้งเป็นข้อผิดพลาด เพื่อจับการสะกดผิด

## 5. Safety

### SR-01 AntiCheatGuard

- ตรวจชื่อ process ทั้งเครื่องและ module ที่โหลดในเกม โดยไม่สนตัวพิมพ์เล็กใหญ่
  - ขึ้นต้นด้วย: `EasyAntiCheat`, `BEService`, `BEClient`, `FACEIT`
  - ตรงทั้งชื่อ: `vgc`, `vgtray`
- ตรวจก่อนเปิด handle, ก่อนเขียนครั้งแรก และทุก 1 วินาทีระหว่าง attach
- **Fail closed:** ตรวจไม่สำเร็จ หรือผลล่าสุดเก่ากว่า 2 วินาที ห้ามเขียน
- เมื่อพบ: หยุดเขียนทุกชนิดทันที **รวมถึงการ restore**, ปิด handle, เก็บ journal ไว้ และแนะนำให้ผู้ใช้ปิดเกม
- สถานะ Blocked คงอยู่จนกว่าจะ attach ใหม่ ถ้ายังมี patch ค้างอยู่ในเกม ต้องเปิดเกมใหม่ก่อนจึงจะ attach ได้ รวมถึง patch ที่ค้างจากการเปิดแอปครั้งก่อนหรือจาก Profile อื่นของเกมเดียวกัน
- ไม่มีตัวเลือกปิด Guard ทั้งใน UI, Profile และ config

### SR-02 ยืนยันเล่นคนเดียว

Core ต้องปฏิเสธการ attach ที่ไม่มีการยืนยันจากผู้ใช้ ไม่ใช่ตรวจเฉพาะใน UI

### SR-03 จุดเขียนเดียว

การเขียนหน่วยความจำทุกทางต้องผ่าน Guard ในชั้นล่างสุดของ Memory Engine

### SR-04 Clean exit

ปิดแอปตามปกติให้หยุด freeze → restore patch ทั้งหมด → ปิด handle ตามลำดับ

## 6. Non-Functional Requirements

- Freeze 10 รายการใช้ CPU ต่ำกว่า 2% ของทั้งเครื่อง (วิธีวัดแบบ Task Manager)
- แอปใช้ manifest `asInvoker`
- การแปลงตัวเลขทั้งหมดใช้ `InvariantCulture`
- Log บันทึกการ attach, scan, patch, restore และสาเหตุที่ปฏิเสธ
- แอปไม่เชื่อมต่ออินเทอร์เน็ต

## 7. โครงสร้างโปรเจกต์

```text
SoloMod/
├── PRD.md
├── CLAUDE.md
├── SoloMod.slnx
├── docs/superpowers/plans/
├── scripts/                  # build DummyGame
├── src/
│   ├── SoloMod.Core/       # Logic ล้วน ไม่อ้างอิง WPF
│   │   ├── Memory/
│   │   ├── Safety/
│   │   ├── Sessions/
│   │   ├── Profiles/         # Phase 2
│   │   ├── Steam/            # Phase 2
│   │   └── Hotkeys/          # Phase 3
│   ├── SoloMod.UI/         # Phase 4
│   ├── SoloMod.Tests/
│   └── DummyGame/            # C++ native
└── profiles/                 # Phase 2
```

## 8. Roadmap

| Phase | ขอบเขต | เสร็จเมื่อ |
|---|---|---|
| 1 | DummyGame, FR-03 (ยกเว้น `aob_pointer`), SR-01 ถึง SR-04 ระดับ Core, attach ด้วย PID | Unit และ Integration Test ผ่านทั้งหมดกับ DummyGame |
| 2 | FR-01, FR-02 (ค้นหา process), FR-05, `aob_pointer`, `profiles/dummy_target.json` | โหลด Profile แล้วสั่ง DummyGame ได้โดยไม่แก้โค้ด |
| 3 | FR-04 | Hotkey ผ่านเกณฑ์กับหน้าต่างทดสอบ |
| 4 | FR-06, manifest, ขอ Admin เมื่อจำเป็น, กู้คืนตอนเปิดแอป | ใช้งานครบวงจรผ่าน UI กับ DummyGame |

ทดสอบกับเกมจริงหลัง Phase 4 เท่านั้น และสำรองไฟล์เซฟก่อนเสมอ

## 9. ความเสี่ยงที่ทราบ

- **Smart App Control:** เครื่องพัฒนาอยู่ในโหมด Evaluation หาก Windows เปลี่ยนเป็นโหมดบังคับ ไฟล์ที่ build เองอาจถูกบล็อก
- **Antivirus:** โปรแกรมที่เขียนหน่วยความจำ process อื่นอาจถูกแจ้งเตือน ให้ตรวจเป็นกรณี ไม่ปิดการป้องกันทั้งระบบ
- **เกมอัปเดต:** offset และ pattern ใช้ไม่ได้ `expected_bytes` และ `expected_matches` ช่วยกัน patch ผิดจุด แต่ `pointer_write` ตรวจไม่ได้ว่าชี้ถูกค่า
- **ถูก kill ระหว่างพัก thread:** เกมอาจค้าง เป็นช่วงสั้นมากแต่กู้คืนจาก journal ไม่ได้
