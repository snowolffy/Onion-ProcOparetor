# เอกสารที่ 2: องค์ประกอบของระบบและการจัดการข้อมูล

**ระบบ:** OnionProcOparetor ระบบควบคุมห้องปฏิบัติการคอมพิวเตอร์
**เวอร์ชันที่อ้างอิง:** 1.2.7 (ชุดติดตั้ง 6 ธ.ค. 2569)
**เอกสารชุดนี้:** [1 สถาปัตยกรรมระบบ](01-system-architecture.md) · [2 องค์ประกอบและการจัดการข้อมูล](02-components-and-data.md) · [3 คู่มือการใช้งาน](03-user-manual.md)

---

## ส่วนที่ 1: องค์ประกอบของระบบ

ระบบประกอบด้วย 9 โปรแกรมและ 2 ไลบรารีกลาง อยู่ใน `src/` ของ solution `OnionProcOparetor.sln`

| โปรเจกต์ | ชนิด | รันที่ | ผู้ใช้ |
|---|---|---|---|
| `OnionProcOparetor.Server` | Windows Service | เครื่อง Server | (ไม่มี UI) |
| `OnionProcOparetor.Agent` | Windows Service (LocalSystem) | เครื่องนักเรียน | (ไม่มี UI) |
| `OnionProcOparetor.AgentTray` | WPF ใน session ผู้ใช้ | เครื่องนักเรียน | นักเรียน / ครูที่หน้าเครื่อง |
| `OnionProcOparetor.ExamShell` | WPF เต็มจอ | เครื่องนักเรียน | นักเรียนระหว่างสอบ |
| `OnionProcOparetor.Console` | WPF | เครื่องครู | Admin / Teacher / Proctor |
| `OnionProcOparetor.OnlineConsole` | Blazor Server (Windows Service) | เครื่อง Server | ครูผ่านมือถือ |
| `OnionProcOparetor.RosterManager` | WPF | เครื่องครู | Admin |
| `OnionProcOparetor.RemoteBridge` | WPF | เครื่องครู | ครู (ผ่านปุ่ม ESP32) |
| `OnionProcOparetor.UninstallHelper` | โปรแกรมเล็ก | ทุกเครื่อง | ผู้ถอนการติดตั้ง |
| `OnionProcOparetor.UI` | ไลบรารี WPF | – | ใช้ร่วม: DialogShell, SplitPane, ConnectionBar, ฟอร์มล็อกอินนักเรียน, เวลาไทย |
| `OnionProcOparetor.MathText` | ไลบรารี WPF | – | แสดงสูตร LaTeX ในโจทย์ |

### 1.1 Server

หัวใจของระบบ เป็นแหล่งข้อมูลเดียว (single source of truth)

**โครงสร้างโค้ด**
- `Program.cs` ตั้งค่าบริการและเรียก `app.MapXxxEndpoints()` เท่านั้น
- `Endpoints/` แยก endpoint ตามฟีเจอร์ประมาณ 40 ไฟล์ เช่น `PollEndpoints`, `ClientEndpoints`, `CommandEndpoints`, `RuleEndpoints`, `WebsiteRuleEndpoints`, `StudentAuthEndpoints`, `Exam*Endpoints`, `FileTransferEndpoints`
- `Hubs/LabHub.cs` คือช่อง SignalR สำหรับ Agent และ Console
- `Data/` มี DbContext 6 ตัวและ `DbModules.cs` ที่เป็นทะเบียนไฟล์ฐานข้อมูล
- `Exam/` เก็บโค้ดของโมดูลสอบทั้งหมด (Models, Logic, การนำเข้า/ส่งออก, RoundWorker)

**บริการเบื้องหลัง (Background services)**

| บริการ | หน้าที่ |
|---|---|
| `ClientOnlineStatusMonitorService` | ตัดสินว่าเครื่องใดออนไลน์/ออฟไลน์จากเวลาที่ติดต่อล่าสุด |
| `CommandResultTimeoutService` | ปิดคำสั่งที่ส่งถึงแล้วแต่ไม่มีผลกลับเป็น TimedOut (คำสั่งไฟล์ 360 วินาที, เครื่องที่ใช้ Tailscale ได้เวลา 2 เท่า) |
| `ProgramClassifier` / `ProgramVerdictService` | ให้คะแนนโปรแกรมที่ไม่รู้จัก (≥70 บล็อก, ≥40 เข้าคิวให้ครูตัดสิน, ต่ำกว่านั้นปล่อย) |
| `OnlineGameLookup` | ค้นชื่อเกมจาก Steam เป็นสัญญาณประกอบการจำแนก |
| `WebsiteCatalogSyncService` | ดึงรายการโดเมนจากแหล่งภายนอกทุก 24 ชั่วโมง (เพดาน 5,000 โดเมนต่อแหล่ง) |
| `DatabaseBackupSchedulerService` / `DatabaseBackupService` | สำรองฐานข้อมูลทั้งชุดตามรอบ |
| `MainDbRetentionService` / `ActivityLogCleanupService` | ลบข้อมูลเก่าตามระยะเวลาที่กำหนด |
| `ScreenBroadcastRelay` | ส่งต่อภาพจอครูไปเครื่องนักเรียน (5–10 fps) |
| `RaiseHandQueue` | คิวนักเรียนที่ยกมือ (อยู่ในหน่วยความจำ) |
| `CertificateManager` | สร้างและดูแลใบรับรอง HTTPS self-signed |
| `TotpService` | ตรวจรหัสฉุกเฉิน |
| `LoginThrottle`, `PasswordHasher`, `AgentAuthenticator` | ความปลอดภัยของการล็อกอินและการยืนยันตัวตนของ Agent |
| `ExamRoundWorker` | จัดการเวลาของรอบสอบ (หมดเวลา, จบรอบอัตโนมัติ) |

**การตั้งค่า (`appsettings.json`)**: พอร์ต (`Server:Port` 8787, `Server:HttpsPort` 8843), ตำแหน่งไฟล์ฐานข้อมูล (`ConnectionStrings:*`), อายุคำสั่ง (`CommandTracking:*`), อายุ log (`Retention:LogEntryDays`), การบังคับ HTTPS (`Security:AllowHttp`) และ Agent Secret (`Security:RequireAgentSecret`)

### 1.2 Agent (เครื่องนักเรียน)

Windows Service สิทธิ์ SYSTEM เป็นผู้บังคับใช้กฎจริง ไม่มี UI

| บริการ | หน้าที่ |
|---|---|
| `Worker` + `ServerClient` + `ServerEndpointState` | poll Server, สลับเส้นทาง LAN/Tailscale |
| `LabHubConnection` | รับคำสั่งทันทีผ่าน SignalR |
| `CommandProcessor` / `CommandResultReporter` | ทำตามคำสั่งและรายงานผล (ตัดคำสั่งซ้ำด้วย commandId) |
| `PublisherChecker` | ตรวจผู้ผลิตจากลายเซ็นดิจิทัล (Authenticode) เป็นหลัก และจากข้อมูลในไฟล์เป็นตัวสำรอง |
| `ProgramControlService` / `ProgramFingerprinter` | คำนวณ SHA-256 ของโปรแกรมที่ไม่รู้จัก ส่งเข้าคิวจำแนก และปิดโปรแกรมที่อยู่ใน blocklist ทันที |
| `WebsiteControlService` / `BrowserHardeningService` | เขียน/ล้าง policy ของ Chrome และ Edge |
| `WebHistoryCollectionService` / `ChromeHistoryReader` | อ่านประวัติเว็บของผู้ใช้ที่ล็อกอินอยู่ ส่งขึ้น Server ทุกนาที |
| `ExamState` / `ExamLockdown` / `ExamSystemPolicy` | ล็อกเครื่องระหว่างสอบ (ปิดโปรแกรมต้องห้าม, บล็อกเว็บทั้งหมด, ปิด Task Manager/สลับผู้ใช้) |
| `BypassCoordinator` / `BypassExamWatcher` | Staff session และการยกเลิกเมื่อมีรอบสอบ |
| `EmergencyCodeService` | ตรวจรหัสฉุกเฉิน TOTP แบบออฟไลน์ |
| `VncSessionManager` | เปิด firewall rule ชั่วคราวสำหรับ VNC |
| `TamperProtectionService` | สร้าง Scheduled Task ของ Watchdog คืนถ้าถูกลบ |
| `AgentTrayRecoveryService` / `UserSessionLauncher` | เปิด AgentTray ใน session ผู้ใช้เมื่อ tray ตาย |
| `TailscaleHealthService` | ตรวจสุขภาพเส้นทางสำรอง |
| `WindowsPowerControl` | ปิด/รีสตาร์ทเครื่อง (เตือนล่วงหน้า 10 วินาที) |

การตรวจจับโปรแกรมใช้ทั้ง WMI event (`__InstanceCreationEvent`) เพื่อจับโปรแกรมที่เปิดใหม่ทันที และสแกนเต็มทุก 10 วินาทีเพื่อจับโปรแกรมที่เปิดค้างไว้ก่อน

### 1.3 AgentTray (เครื่องนักเรียน)

Windows Service รันใน Session 0 จึงแสดงหน้าจอหรือจับภาพหน้าจอไม่ได้ AgentTray จึงรันในทุก session ของผู้ใช้เพื่อทำงานส่วนที่ต้องอยู่บนจอจริง ได้แก่

- จอล็อก (เต็มจอทุกจอ, พื้นดำ, ปลดได้จากครูเท่านั้น)
- จอล็อกอินนักเรียนและการ์ดแสดงชื่อนักเรียน
- ป๊อปอัปข้อความจากครู, แจ้งเตือนก่อนปิดเครื่อง
- ปุ่มยกมือ, หน้าต่างส่งไฟล์ให้ครู, หน้าต่างดูจอครู
- เปิด UltraVNC (`winvnc.exe`) และ Exam Shell (เปิดใหม่ทุก 2 วินาทีถ้าถูกปิด)
- ไอคอนในถาด 3 สถานะ: เชื่อมต่อปกติ / Agent ติดต่อ Server ไม่ได้ / Tray คุยกับ Agent ไม่ได้
- หน้าสถานะที่ต้องล็อกอินด้วยบัญชีครู (สำหรับเริ่ม Staff session)

AgentTray คุยกับ Agent ผ่าน named pipe (สิทธิ์เฉพาะ LocalSystem และเจ้าของ process) และ loopback `127.0.0.1:8788` ที่ใช้ secret ร่วมกัน

<!-- ภาพ: 3-26-tray-menu.png | ไอคอนและเมนูของ AgentTray ในถาด | คลิกขวาไอคอนหัวหอมในถาดบนเครื่องนักเรียน ถ่ายเฉพาะมุมขวาล่างให้เห็นไอคอนและเมนู -->

### 1.4 Exam Shell (เครื่องนักเรียน)

โปรแกรมสอบเต็มจอ ไม่มีเบราว์เซอร์ฝังอยู่

- จอรอเริ่ม: ล็อกอินด้วยบัญชีนักเรียน, กรอกชื่อ/โรงเรียน/เลขที่นั่ง, หรือไม่ระบุตัว (ตามที่ชุดสอบกำหนด)
- หน้าทำโจทย์: ปรนัย, ถูก/ผิด, เติมคำ, อัตนัย, รูปภาพ, สูตร LaTeX, ตัวจับเวลาจากนาฬิกา Server
- ส่งคำตอบขึ้น Server ทีละข้อ รีบูตกลางสอบแล้วกลับมาทำต่อได้
- ล็อกคีย์ลัด (Win, Alt+Tab, Alt+F4, Ctrl+Esc, Ctrl+Shift+Esc ฯลฯ)

<!-- ภาพ: 3-13-exam-shell.png | Exam Shell หน้าทำโจทย์บนเครื่องนักเรียน | เปิดรอบทดลองกับเครื่องเดียว ถ่ายหน้าทำโจทย์ที่มีตัวจับเวลาและตัวเลือก -->

### 1.5 Console (เครื่องครู)

แอป WPF หลักของครู เมนูด้านซ้ายสร้างจากรายการโมดูลที่เปิดและบทบาทของผู้ใช้ (ดูรายละเอียดในเอกสารที่ 3) หน้าย่อยเปิดเป็น dialog กลางจอหรือแผงสไลด์ด้านขวา มีธีมสว่าง/มืด แสดงเวลาไทย และ toast มุมขวาล่าง

<!-- ภาพ: 3-03-console-overview.png | หน้าจอหลักของ Console | หน้า Clients ที่เลือก 1 เครื่อง ให้เห็นเมนูซ้าย พื้นที่หลัก และแผงขวาพร้อมกัน -->

### 1.6 OnlineConsole (มือถือ)

Blazor Server ที่รันบนเครื่อง Server และเปิดผ่าน Tailscale มีฟีเจอร์ส่วนใหญ่เทียบเท่า Console สำหรับใช้นอกห้อง ส่วนงานคลังโจทย์และการตรวจอัตนัยต้องทำใน Console ส่งคำขอล็อกอินต่อไปที่ Server บน `127.0.0.1:8787` จึงต้องติดตั้งบนเครื่องเดียวกับ Server

<!-- ภาพ: 3-23-onlineconsole-mobile.png | OnlineConsole บนมือถือ | แคปหน้าจอมือถือหน้ารายการเครื่องหลังล็อกอินผ่าน Tailscale -->

### 1.7 Roster Manager

จัดการบัญชีนักเรียน: นำเข้าจาก CSV/Excel (จับคู่คอลัมน์ได้), สร้างรหัสผ่านสุ่ม 6 หลัก, พิมพ์ใบแจกรหัส (A4 ละ 10 ใบ), รีเซ็ตรหัส, ปลดล็อกบัญชี และเลื่อนชั้นปี (ระบบสำรองข้อมูลให้ก่อนเลื่อน)

<!-- ภาพ: 3-18-roster-import.png | Roster Manager ขั้นจับคู่คอลัมน์ตอนนำเข้า | ใช้ไฟล์ตัวอย่างหรือรายชื่อทดสอบ ไม่ใช้รายชื่อนักเรียนจริง -->

### 1.8 RemoteBridge

ตัวกลางระหว่างกล่องควบคุม ESP32 (ปุ่มหมุน + ปุ่ม OK + จอ OLED) กับ Server ให้ครูล็อก/ปลดล็อกห้องได้จากอุปกรณ์จริง เชื่อมต่อผ่าน Cloudflare Tunnel

<!-- ภาพ: 2-01-esp32-box.jpg | กล่องควบคุม ESP32 (ปุ่มหมุน ปุ่ม OK และจอ OLED) | ภาพถ่ายตัวกล่องจริง ให้จอ OLED แสดงเมนูอยู่ -->
<!-- ภาพ: 2-02-remotebridge.png | หน้าต่างสถานะของ RemoteBridge | หน้าต่าง RemoteBridge ตอนเชื่อมต่อ Server และกล่องแล้ว -->

### 1.9 UninstallHelper

โปรแกรมเดียวที่ใช้ร่วมกันทั้งสองชุดติดตั้ง ถามรหัสผ่านถอนการติดตั้ง (หรือให้ล็อกอินด้วยบัญชี Server) ก่อนถอน เพื่อกันนักเรียนถอนโปรแกรมเอง

---

## ส่วนที่ 2: การจัดการข้อมูล

### 2.1 หลักการ

1. **ข้อมูลถาวรอยู่ที่ Server เท่านั้น** เครื่องนักเรียนถือสถานะในหน่วยความจำ (เช่น รายการโมดูลที่เปิด สถานะสอบ สถานะ bypass) และหายเมื่อรีบูต ซึ่งตั้งใจไว้เพราะ disk freeze
2. **หนึ่งโมดูล หนึ่งไฟล์ฐานข้อมูล** ทุกไฟล์เป็น SQLite โหมด WAL มี DbContext และโฟลเดอร์ migration ของตัวเอง
3. **ไม่มี Foreign Key ข้ามไฟล์** อ้างกันด้วย ID ธรรมดา เช่น `ExamAttempt` อ้าง `StudentId` ใน `signin.db` และ `ClientGuid` ใน `core.db`
4. **การเปลี่ยนโครงสร้างหลังขึ้นระบบจริงต้องเป็นแบบเพิ่มเท่านั้น (additive)** ห้ามลบหรือเปลี่ยนชื่อคอลัมน์ Server จะ migrate เองตอนเริ่มทำงาน

### 2.2 ไฟล์ฐานข้อมูล

ทุกไฟล์อยู่ที่ `C:\ProgramData\OnionProcOparetor\` บนเครื่อง Server

| ไฟล์ | DbContext | ตาราง |
|---|---|---|
| `core.db` | `CoreDbContext` | `ClientMachines`, `ClientCommands`, `Rules`, `RuleOverrides`, `ProgramVerdicts`, `LogEntries`, `GlobalStates`, `AdminUsers`, `AuthTokens`, `Rooms`, `BackupSettings`, `EmergencyCodeSettings`, `EmergencyCodeUsages`, `ModuleSwitches`, `AdminUiPrefs` |
| `website.db` | `WebsiteDbContext` | `WebsiteRules`, `WebsiteCatalogSources`, `BrowserHardeningSettings`, `AllowListPresets`, `AllowListPresetDomains`, `WebVisits` |
| `signin.db` | `SignInDbContext` | `Students`, `StudentSessions`, `SignInSettings` |
| `teaching.db` | `TeachingDbContext` | `LaunchablePrograms`, `DistributedFiles`, `FileCollectionJobs`, `CollectedFiles` |
| `exam.db` | `ExamDbContext` | `QuestionBanks`, `Questions`, `ExamSets`, `ExamSetSources`, `ExamRounds`, `ExamRoundClients`, `ExamAttempts`, `ExamAnswers`, `ExamEvents`, `ExamSettings` |
| `activitylog.db` | `ActivityLogDbContext` | `ActivityLogEntries` |

### 2.3 ตารางหลักและความหมาย

**core.db**

| ตาราง | ข้อมูลสำคัญ | หมายเหตุ |
|---|---|---|
| `ClientMachines` | `ClientGuid` (สร้างตอนติดตั้ง), ชื่อเครื่อง, IP ล่าสุด, `IsEnabled` (สวิตช์รายเครื่อง), `UsingFallback`, `LastSeenAt`, นักเรียนที่ใช้อยู่, hash ของ Agent Secret | สถานะออนไลน์และ Tailscale คำนวณในหน่วยความจำ ไม่ได้เก็บลงไฟล์ |
| `ClientCommands` | ชนิดคำสั่ง, payload (JSON), `Status` (ส่งถึงหรือยัง), `ExecutionStatus` (ทำสำเร็จไหม), `ExpiresAt`, `BatchId` | คำสั่งที่สั่งทั้งห้องพร้อมกันใช้ `BatchId` เดียวกัน |
| `Rules` / `RuleOverrides` | ชื่อผู้ผลิต, คำในชื่อ process, ต้องมีลายเซ็นหรือไม่, การกระทำ (ปิด/รันคำสั่ง) / การเปิด-ปิดกฎแยกรายเครื่อง | override ชนะกฎหลักเสมอ |
| `ProgramVerdicts` | SHA-256, คะแนน, ผลตัดสิน (Block/Flag/Allow), `IsManual` | คำตัดสินของครู (`IsManual`) ชนะอัลกอริทึม |
| `LogEntries` | เหตุการณ์จาก Agent เช่น ปิดโปรแกรมตามกฎ | – |
| `GlobalStates` | สวิตช์บังคับใช้ทั้งระบบ | ใช้แบบ AND กับสวิตช์รายเครื่อง |
| `AdminUsers` / `AuthTokens` | username, ชื่อที่แสดง, บทบาท, วันหมดอายุบัญชี, ขอบเขตผู้คุมสอบ / token อายุ 12 ชั่วโมง | รหัสผ่านเป็น PBKDF2 + salt |
| `ModuleSwitches` | สวิตช์ของแต่ละโมดูล | ไม่มีแถว = เปิด |

**signin.db**

| ตาราง | ข้อมูลสำคัญ |
|---|---|
| `Students` | รหัสนักเรียน, ชื่อ-สกุล, อีเมลโรงเรียน, ห้องเรียน, hash รหัสผ่าน, ต้องเปลี่ยนรหัสหรือไม่, จำนวนครั้งที่กรอกผิด, ถูกล็อก/ปิดบัญชี |
| `StudentSessions` | นักเรียนคนใดใช้เครื่องใด เริ่ม/จบเมื่อไร และจบด้วยเหตุใด (ใช้ทำรายงานประวัติการใช้เครื่อง) |
| `SignInSettings` | โหมดบังคับล็อกอิน (ค่าเริ่มต้นปิด), ความยาวรหัสขั้นต่ำ 6, ล็อกเมื่อผิด 5 ครั้ง, ออกเองเมื่อไม่ใช้งาน 15 นาที, ล็อกอินเครื่องใหม่แล้วเตะเครื่องเดิม, ข้อความบนจอล็อก |

**exam.db**

```mermaid
erDiagram
    QuestionBank ||--o{ Question : มี
    ExamSet ||--o{ ExamSetSource : ดึงโจทย์จาก
    ExamSetSource }o--|| QuestionBank : อ้าง
    ExamSet ||--o{ ExamRound : ใช้ใน
    ExamRound ||--o{ ExamRoundClient : เครื่องในรอบ
    ExamRound ||--o{ ExamAttempt : การทำข้อสอบ
    ExamAttempt ||--o{ ExamAnswer : คำตอบรายข้อ
    ExamRound ||--o{ ExamEvent : เหตุการณ์
```

- `ExamSet` เก็บการตั้งค่าชุดสอบ: เวลาสอบ, วิธีระบุตัวผู้สอบ, การแสดงคะแนน, การสลับข้อ/ตัวเลือก, สุ่ม N ข้อ, ห้ามย้อนข้อ, โลโก้
- `ExamRound` มีสถานะ Lobby → Running → Ended
- `ExamAnswer` บันทึกทีละข้อแบบ idempotent (ใช้ลำดับ `clientSeq` กันคำตอบเก่าทับคำตอบใหม่)
- `ExamEvent` เก็บเหตุการณ์ เช่น รีบูต, เปิดโปรแกรมต้องห้าม, ปิด Exam Shell

### 2.4 ไฟล์ที่ไม่ได้อยู่ในฐานข้อมูล

| ข้อมูล | ตำแหน่ง |
|---|---|
| ไฟล์ที่ครูแจกและไฟล์ที่เก็บจากนักเรียน | `%ProgramData%\OnionProcOparetor\files` (เปลี่ยนได้ในตั้งค่า) แยกโฟลเดอร์ตามงานและชื่อนักเรียน |
| รูปในโจทย์ | `{ที่เก็บไฟล์}\exam-assets` (ไม่เกิน 5 MB ต่อรูป ตรวจชนิดไฟล์จาก magic bytes) |
| ใบรับรอง HTTPS | `%ProgramData%\OnionProcOparetor\` |
| ไฟล์สำรองฐานข้อมูล | ตามที่ตั้งใน `BackupSettings.StoragePath` |
| Log ของโปรแกรม | `server.log` บน Server, `agent.log` บนเครื่องนักเรียน (หายเมื่อรีบูต) |

### 2.5 วงจรชีวิตของข้อมูล (Retention)

| ข้อมูล | เก็บนาน | ผู้ลบ |
|---|---|---|
| `LogEntries` (เหตุการณ์จาก Agent) | 90 วัน (ตั้งได้ที่ `Retention:LogEntryDays`) | `MainDbRetentionService` |
| `AuthTokens` ที่หมดอายุ | ลบทันทีที่หมดอายุ | `MainDbRetentionService` |
| `WebVisits` (ประวัติเว็บ) | 7 วัน | `MainDbRetentionService` |
| `ActivityLogEntries` | 7 วัน | `ActivityLogCleanupService` |
| `ClientCommands` เชิงเหตุการณ์ | หมดอายุใน 3 นาที (เปลี่ยนเป็น Expired ไม่ได้ลบ) | ตรวจตอน poll |
| บัญชีนักเรียน, ผลสอบ, กฎ | ถาวรจนกว่าผู้ดูแลจะลบ | – |
| ชุดสำรองข้อมูล | เก็บ 14 ชุดล่าสุด (ค่าเริ่มต้น) | `DatabaseBackupService` |

### 2.6 การสำรองและกู้คืนข้อมูล

- **ความถี่:** รายวัน (ค่าเริ่มต้น) หรือรายสัปดาห์ ตั้งได้ในหน้าตั้งค่า › สำรองข้อมูล
- **หนึ่งชุด = ทุกไฟล์ในเวลาเดียวกัน** ตั้งชื่อ `{โมดูล}-{เวลา}.db` ทำให้ข้อมูลข้ามโมดูลสอดคล้องกันเสมอ
- **กู้คืนทั้งชุด:** ใช้ SQLite online backup แล้วตรวจด้วย `quick_check` และสำรองสถานะปัจจุบันไว้ก่อนเสมอ การกู้ `core.db` จะคืนบัญชีผู้ใช้และ token ไปเป็นค่า ณ เวลานั้นด้วย
- **สำรองอัตโนมัติก่อนงานเสี่ยง:** ก่อนเลื่อนชั้นปีนักเรียน และก่อนลบข้อมูลของโมดูล (ถ้าสำรองไม่สำเร็จ จะไม่ลบ)
- **Server ที่เจอฐานข้อมูลใหม่จะสำรองทันทีตอนเริ่ม** ดังนั้นต้องตั้งที่เก็บสำรองให้ถูกต้องหลังติดตั้ง

<!-- ภาพ: 3-22-settings-backup.png | ตั้งค่า › สำรองข้อมูล | หน้าสำรองข้อมูลที่เห็นที่เก็บ ความถี่ และรายการชุดสำรอง -->

### 2.7 การไหลของข้อมูลที่สำคัญ

**การบันทึกเหตุการณ์ปิดโปรแกรม**
Agent ตรวจพบโปรแกรม → ตรวจผู้ผลิต/ลายนิ้วมือ → ปิด process → ส่ง `POST /api/logs` → แถวใน `LogEntries` → แสดงในหน้า "บันทึก" และ "เหตุการณ์ล่าสุด" ของหน้าแรก

**โปรแกรมที่ไม่รู้จัก**
Agent คำนวณ SHA-256 → เข้าคิวส่งเป็นชุด → Server ให้คะแนนแล้วเขียน `ProgramVerdicts` → ถ้าบล็อก จะส่ง blocklist ไปกับ poll ครั้งถัดไป (ส่งเฉพาะเมื่อมีการเปลี่ยนแปลง) → Agent ปิดทันทีเมื่อพบอีก
ระหว่างที่ยังไม่รู้ผล ระบบจะปล่อยให้โปรแกรมทำงานโดยตั้งใจ (fail-open) เพราะถ้าห้ามทุกโปรแกรมที่ไม่รู้จัก Windows จะทำงานไม่ได้ตั้งแต่บูต

**การสอบ**
Exam Shell ส่งคำตอบทีละข้อ (`PUT /api/exam/agent/attempts/{id}/answers/{qid}`) → `ExamAnswers` → ตรวจอัตโนมัติเมื่อส่ง → ครูตรวจอัตนัยใน Console → ประกาศคะแนน → ส่งออกเป็น Excel

### 2.8 ความเป็นส่วนตัวของข้อมูล

- รหัสผ่านทุกบัญชีเก็บเป็น hash ย้อนกลับไม่ได้ ใบแจกรหัสพิมพ์ได้เฉพาะตอนสร้างหรือรีเซ็ต
- ประวัติเว็บเก็บเพียง 7 วัน
- รายงานประวัติการใช้เครื่องใช้ดูประกอบเท่านั้น ไม่ใช่ใบเช็คชื่อทางการ
- Activity Log บันทึกทั้ง username และชื่อที่แสดง ณ เวลานั้น เพื่อให้ตรวจย้อนหลังได้ว่าใครทำอะไร
