<p align="center">
  <img src="docs/assets/banner.png" alt="Onion ProcOparetor: ระบบควบคุมห้องปฏิบัติการคอมพิวเตอร์ของโรงเรียน" width="100%">
</p>

<p align="center">
  <img alt="version" src="https://img.shields.io/badge/version-1.2.7-F5A623?style=flat-square&labelColor=241E1A">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-F5A623?style=flat-square&labelColor=241E1A&logo=dotnet&logoColor=F1EAE3">
  <img alt="Windows" src="https://img.shields.io/badge/Windows-10%20%2F%2011-F5A623?style=flat-square&labelColor=241E1A">
  <img alt="EF Core SQLite" src="https://img.shields.io/badge/EF%20Core-SQLite-F5A623?style=flat-square&labelColor=241E1A">
  <img alt="WiX v5" src="https://img.shields.io/badge/installer-WiX%20v5-F5A623?style=flat-square&labelColor=241E1A">
  <img alt="in use" src="https://img.shields.io/badge/ใช้งานจริง-40%20เครื่อง-D6890F?style=flat-square&labelColor=241E1A">
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-F5A623?style=flat-square&labelColor=241E1A"></a>
</p>

<p align="center">
  <a href="#features"><b>ความสามารถ</b></a> ·
  <a href="#screenshots"><b>ภาพหน้าจอ</b></a> ·
  <a href="#architecture"><b>สถาปัตยกรรม</b></a> ·
  <a href="#docs"><b>เอกสาร</b></a> ·
  <a href="#develop"><b>เริ่มพัฒนา</b></a>
</p>

ระบบควบคุมห้องคอมพิวเตอร์ที่ใช้งานจริงกับเครื่องนักเรียน 40 เครื่องของโรงเรียน ครูใช้ควบคุมโปรแกรมและเว็บไซต์ ดูและล็อกจอนักเรียน จัดสอบบนเครื่อง และสั่งงานจากมือถือหรือปุ่มควบคุมจริง ระบบออกแบบมาให้ทำงานร่วมกับ **Reboot Restore Rx** ที่คืนสภาพดิสก์ทุกครั้งที่เปิดเครื่อง

> **English:** A classroom management system for a 40-seat school computer lab. It enforces program and website rules, gives teachers live view and remote control of student screens, runs on-machine exams, and can be driven from a phone or a physical ESP32 remote. It is built on .NET 10 and designed around disk-freeze software (Reboot Restore Rx), so all state lives on the server.

> [!NOTE]
> ชื่อ "Onion" มาจาก **O**h **N**o, **I**t's **O**bserving **N**ow

<a id="features"></a>
## <img src="docs/assets/icons/layers.svg" width="24" height="24" align="top" alt=""> ทำอะไรได้บ้าง

| | ความสามารถ | รายละเอียด |
|:-:|---|---|
| <img src="docs/assets/icons/tile-shield-check.svg" width="32" alt=""> | **ควบคุมโปรแกรม** | ปิดโปรแกรมตามผู้ผลิต (Authenticode publisher) และจำแนกเกม/emulator อัตโนมัติด้วยคะแนนและลายนิ้วมือไฟล์ SHA-256 โดยครูเป็นผู้ตัดสินสุดท้าย |
| <img src="docs/assets/icons/tile-globe.svg" width="32" alt=""> | **ควบคุมเว็บไซต์** | บล็อกเว็บใน Chrome และ Edge ผ่าน Enterprise Policy, ชุด Allow-list, ป้องกันการเลี่ยง (extension, InPrivate, DevTools) และประวัติเว็บ |
| <img src="docs/assets/icons/tile-monitor.svg" width="32" alt=""> | **ควบคุมห้องเรียน** | ล็อก/ปลดล็อกจอ, ส่งข้อความ, ปิด/รีสตาร์ทเครื่อง, Live View จอทุกเครื่อง, ควบคุมจอเครื่องเดียวผ่าน VNC |
| <img src="docs/assets/icons/tile-presentation.svg" width="32" alt=""> | **เครื่องมือสอน** | เปิด URL/โปรแกรมทั้งห้อง, ยกมือ, แจก/เก็บไฟล์, ส่งจอครูพร้อมเครื่องมือวาด |
| <img src="docs/assets/icons/tile-clipboard-check.svg" width="32" alt=""> | **ระบบสอบ** | คลังโจทย์ (รองรับรูปและสูตร LaTeX), ชุดสอบ, คุมสอบแบบสด, Exam Shell เต็มจอบนเครื่องนักเรียน, ตรวจและส่งออก Excel |
| <img src="docs/assets/icons/tile-users.svg" width="32" alt=""> | **บัญชีนักเรียน** | ล็อกอินรายบุคคล, นำเข้ารายชื่อจาก CSV, เลื่อนชั้นปี, พิมพ์ใบแจกรหัส, ประวัติการใช้เครื่อง |
| <img src="docs/assets/icons/tile-smartphone.svg" width="32" alt=""> | **ควบคุมระยะไกล** | OnlineConsole บนมือถือผ่าน Tailscale และกล่องปุ่มหมุน ESP32 ที่ล็อกทั้งห้องได้ในปุ่มเดียว |
| <img src="docs/assets/icons/tile-lock.svg" width="32" alt=""> | **ทนต่อการถูกปิด** | Tamper watchdog, ทำงานต่อด้วยกฎล่าสุดเมื่อ Server หาย (fail-secure), สลับไป Tailscale เมื่อ LAN ล่ม, รหัสฉุกเฉิน TOTP |

<a id="screenshots"></a>
## <img src="docs/assets/icons/camera.svg" width="24" height="24" align="top" alt=""> ภาพหน้าจอ

> ภาพหน้าจอกำลังจัดทำ ระหว่างนี้ดูภาพรวมได้จาก[เอกสารสถาปัตยกรรม](docs/01-system-architecture.md)

<a id="architecture"></a>
## <img src="docs/assets/icons/network.svg" width="24" height="24" align="top" alt=""> สถาปัตยกรรม

```mermaid
%%{init: {"theme":"base","themeVariables":{"primaryColor":"#FFF4E0","primaryBorderColor":"#D6890F","primaryTextColor":"#1F2430","lineColor":"#8E96A3","clusterBkg":"#F1F2F5","clusterBorder":"#B4BAC5","fontFamily":"Segoe UI, Leelawadee UI, sans-serif"}}}%%
flowchart LR
    subgraph SRV["เครื่อง Server"]
        S["Server<br/>REST API + SignalR"]
        DB[("SQLite<br/>1 โมดูล = 1 ไฟล์")]
        OC["OnlineConsole<br/>Blazor Server"]
        S --- DB
        OC --> S
    end
    subgraph TCH["เครื่องครู"]
        C["Console (WPF)"]
        R["Roster Manager"]
        RB["RemoteBridge"]
    end
    subgraph STU["เครื่องนักเรียน x40"]
        A["Agent<br/>Windows Service"]
        T["AgentTray"]
        E["Exam Shell"]
        A <--> T
        T --> E
    end
    MOB["มือถือครู"] -->|Tailscale| OC
    ESP["ESP32 knob"] --> RB
    C --> S
    R --> S
    RB --> S
    A -->|poll + SignalR<br/>LAN / Tailscale สำรอง| S
```

**หลักการออกแบบ**
- **Server เป็นศูนย์กลางเดียว** เครื่องนักเรียนไม่เก็บสถานะถาวรเลย เพราะดิสก์ถูกคืนค่าทุกครั้งที่รีบูต จึงดึงกฎใหม่จาก Server ทุกรอบ
- **Core + โมดูล** แต่ละโมดูล (Website, Sign-in, Teaching, Exam, Activity Log) มี DbContext และไฟล์ `.db` ของตัวเอง เปิด/ปิดได้จาก Server โดยไม่ต้องมีระบบ plugin
- **ส่งคำสั่ง 2 ทาง** คำสั่งไปทาง SignalR ทันที และพักไว้ในคิวให้ poll มารับด้วย ฝั่ง Agent ตัดคำสั่งซ้ำด้วย commandId
- **คำสั่งมีอายุ** คำสั่งเชิงเหตุการณ์หมดอายุใน 3 นาที เครื่องที่ปิดอยู่ตอนครูสั่ง "ปิดทั้งห้อง" จะไม่ดับเองตอนเปิดเครื่องวันรุ่งขึ้น
- **การสอบชนะทุกอย่าง** ระหว่างรอบสอบ สวิตช์ปิดระบบและ Staff session จะไม่มีผล

### ส่วนประกอบ

| โปรเจกต์ | หน้าที่ | ติดตั้งที่ |
|---|---|---|
| `OnionProcOparetor.Server` | Minimal API + SignalR + EF Core/SQLite รันเป็น Windows Service | Server |
| `OnionProcOparetor.Console` | แอปควบคุมของครู (WPF) | เครื่องครู |
| `OnionProcOparetor.OnlineConsole` | เวอร์ชันเว็บสำหรับมือถือ (Blazor Server) | Server |
| `OnionProcOparetor.RosterManager` | จัดการรายชื่อและบัญชีนักเรียน (WPF) | เครื่องครู |
| `OnionProcOparetor.RemoteBridge` | ตัวกลางระหว่างกล่อง ESP32 กับ Server | เครื่องครู |
| `OnionProcOparetor.Agent` | บังคับใช้กฎบนเครื่องนักเรียน (Windows Service, SYSTEM) | เครื่องนักเรียน |
| `OnionProcOparetor.AgentTray` | จอล็อก ข้อความ VNC และล็อกอินนักเรียน ใน session ผู้ใช้ | เครื่องนักเรียน |
| `OnionProcOparetor.ExamShell` | โปรแกรมทำข้อสอบเต็มจอ | เครื่องนักเรียน |
| `OnionProcOparetor.UI` / `.MathText` | ไลบรารี UI กลาง (ธีมสว่าง/มืด) และตัวแสดงสูตร LaTeX | ใช้ร่วม |
| `OnionProcOparetor.UninstallHelper` | ตัวช่วยถอนการติดตั้งแบบต้องยืนยันตัวตน | ทั้ง 2 MSI |
| `firmware/RemoteLockKnob` | เฟิร์มแวร์ ESP32 (ปุ่มหมุน + ปุ่ม OK + จอ OLED) | กล่องควบคุม |

<a id="docs"></a>
## <img src="docs/assets/icons/book-open.svg" width="24" height="24" align="top" alt=""> เอกสาร

| เอกสาร | Markdown | Word |
|---|---|---|
| 1. สถาปัตยกรรมระบบ | [อ่าน](docs/01-system-architecture.md) | [ดาวน์โหลด](docs/word/01-สถาปัตยกรรมระบบ.docx) |
| 2. องค์ประกอบและการจัดการข้อมูล | [อ่าน](docs/02-components-and-data.md) | [ดาวน์โหลด](docs/word/02-องค์ประกอบและการจัดการข้อมูล.docx) |
| 3. คู่มือการใช้งาน | [อ่าน](docs/03-user-manual.md) | [ดาวน์โหลด](docs/word/03-คู่มือการใช้งาน.docx) |

ไฟล์ Word สร้างจาก Markdown ด้วย [`tools/docs-word`](tools/docs-word) ในธีมเดียวกับโปรแกรม

<a id="develop"></a>
## <img src="docs/assets/icons/terminal.svg" width="24" height="24" align="top" alt=""> เริ่มพัฒนา

**สิ่งที่ต้องมี:** Windows 10/11, .NET 10 SDK, และ [WiX Toolset v5](https://wixtoolset.org/) ถ้าจะสร้างตัวติดตั้ง

```powershell
git clone https://github.com/snowolffy/Onion-ProcOparetor
cd Onion-ProcOparetor
dotnet build OnionProcOparetor.sln -c Release
```

### รัน Server ทดสอบ

แยกพอร์ตและฐานข้อมูลไว้ในโฟลเดอร์ชั่วคราว ไม่ให้ชนกับ Server ที่ติดตั้งจริงในเครื่อง

```powershell
$t = "$env:TEMP\onion-dev"; New-Item -ItemType Directory -Force $t | Out-Null
$env:Server__Port = "18787"
foreach ($m in "Core","Website","SignIn","Teaching","Exam","ActivityLog") {
    Set-Item "env:ConnectionStrings__${m}Connection" "Data Source=$t\$($m.ToLower()).db"
}
dotnet run --project src\OnionProcOparetor.Server

# สร้างบัญชี Administrator ครั้งแรก (เรียกได้จากเครื่อง Server เองเท่านั้น)
Invoke-RestMethod -Uri "http://localhost:18787/api/auth/setup" -Method Post
```

> [!IMPORTANT]
> บัญชีที่ได้จาก setup ยังใช้รหัสผ่านเริ่มต้น API ส่วนใหญ่จะตอบ `403` จนกว่าจะเปลี่ยนรหัสผ่าน ซึ่งเป็นการบังคับโดยตั้งใจ
> Server ที่เจอฐานข้อมูลใหม่จะสำรองข้อมูลทันที ถ้าไม่อยากให้ลง `C:\ProgramData\OnionProcOparetor\backups` ให้เปลี่ยนที่เก็บในหน้า **ตั้งค่า › สำรองข้อมูล**

จากนั้นเปิด Console แล้วต่อไปที่ `localhost:18787`

```powershell
dotnet run --project src\OnionProcOparetor.Console
```

### สร้างตัวติดตั้ง

```powershell
dotnet tool install --global wix --version 5.0.2   # ต้องเป็น v5
.\installer\publish-all.ps1
```

ได้ MSI 2 ตัวที่ `installer\output\` ซึ่งแยกขาดจากกัน

| MSI | ติดตั้งที่ |
|---|---|
| `OnionProcOparetor-Server-Console-Setup.msi` | Server และเครื่องครู (เลือกได้: Server, Console, OnlineConsole, Roster Manager) |
| `OnionProcOparetor-Agent-Setup.msi` | เครื่องนักเรียน ติดตั้งตอนปิด Reboot Restore Rx |

> [!TIP]
> สคริปต์จะ bump `FileVersion` ให้ทุกรอบ ถ้าไม่ bump ตอนอัปเกรด Windows Installer จะข้ามไฟล์ที่เวอร์ชันเท่าเดิม

ตัวติดตั้ง Agent ต้องใช้ไฟล์ติดตั้ง Tailscale ซึ่งไม่ได้แนบไว้ใน repo ดูวิธีเตรียมที่ [`src/OnionProcOparetor.Agent/TailscaleBundle/README.md`](src/OnionProcOparetor.Agent/TailscaleBundle/README.md)

## <img src="docs/assets/icons/folder-tree.svg" width="24" height="24" align="top" alt=""> โครงสร้าง repo

```text
├── src/          โค้ดทุกโปรเจกต์ (ดูตารางส่วนประกอบ)
├── installer/    WiX v5: MSI 2 ตัว + publish-all.ps1 + CustomActions
├── firmware/     เฟิร์มแวร์ ESP32 ของกล่องควบคุม
├── assets/       ไอคอนต้นฉบับ
├── docs/         เอกสาร 3 ชุด (Markdown + Word) และภาพประกอบ
└── tools/        ตัวสร้างไฟล์ Word จาก Markdown
```

## <img src="docs/assets/icons/bot.svg" width="24" height="24" align="top" alt=""> การพัฒนาร่วมกับ AI

โปรเจกต์นี้ไม่ได้เขียนด้วยมือ 100% ผู้พัฒนาเป็นคนกำหนดโจทย์ ออกแบบระบบ ตัดสินใจ และทดสอบกับเครื่องจริงในห้องแล็บ โดยใช้ [Claude Code](https://claude.com/claude-code) ของ Anthropic ช่วยเขียนโค้ด ออกแบบหน้าจอ และร่างเอกสาร

> **English:** This project was not hand-written end to end. The author defined the problem, designed the system, made the decisions and tested on real lab machines, with substantial help from Claude Code (Anthropic) for writing code, UI and documentation.

## <img src="docs/assets/icons/scale.svg" width="24" height="24" align="top" alt=""> License

โค้ดของโปรเจกต์นี้ใช้ [MIT License](LICENSE) © 2026 snowolffy นำไปใช้ แก้ไข และแจกต่อได้ โดยต้องคงข้อความลิขสิทธิ์ไว้

ส่วนประกอบของบุคคลที่สามที่แนบมาด้วย ได้แก่ **UltraVNC** (GPL v2) และ **noVNC** (MPL 2.0) ยังใช้ license ของตัวเอง ไม่ได้อยู่ภายใต้ MIT ตัวติดตั้งทั้ง 2 ตัวก็แสดงข้อความเดียวกันนี้ในหน้า License Agreement รายละเอียดอยู่ที่ [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

---

<p align="center">
  <img src="src/OnionProcOparetor.Console/Theme/logo.png" width="40" alt=""><br>
  <sub>พัฒนาเพื่อใช้ในห้องปฏิบัติการคอมพิวเตอร์ของโรงเรียน · .NET 10 · 2026</sub><br>
  <sub>ไอคอนจาก <a href="https://lucide.dev">Lucide</a> (<a href="https://lucide.dev/license">ISC License</a>, © Lucide Icons and Contributors)</sub>
</p>
