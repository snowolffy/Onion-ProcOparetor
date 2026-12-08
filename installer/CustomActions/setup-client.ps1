# รันหลัง OnionAgent's files ถูกคัดลอกเสร็จแล้ว (deferred CA, sequence After="InstallServices" -
# WiX's declarative <ServiceInstall> ใน AgentExeComponent สร้าง service ไปแล้วตอนนั้น, ยังไม่ start)
# ทำหน้าที่เดียวกับ CurStepChanged(ssPostInstall) เดิมใน OnionProcOparetor.iss ที่เหลือ: patch
# BaseUrl ใน appsettings.json ทั้ง 2 ไฟล์, ตั้ง recovery, แล้วค่อย start เป็นลำดับสุดท้าย - ต้องเรียง
# ลำดับนี้เท่านั้น (ห้าม start ก่อน patch config เสร็จ) เหมือน .iss เดิม เพราะเคยเจอ race condition
# จริงตอน deploy มาก่อนแล้ว

param(
    [Parameter(Mandatory = $true)][string]$InstallDir,
    [Parameter(Mandatory = $true)][string]$ServerAddr,
    [string]$FallbackServerAddr = "",
    [string]$UninstallPassword = "",
    [string]$EmergencyTotpSecret = ""
)

$ErrorActionPreference = "Continue"
$logPath = Join-Path $InstallDir "install-client-setup.log"

function Write-Log([string]$Message) {
    "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $Message" | Out-File -FilePath $logPath -Append -Encoding utf8
}

function Patch-BaseUrl([string]$AppSettingsPath, [string]$NewBaseUrl) {
    if (-not (Test-Path $AppSettingsPath)) {
        Write-Log "SKIP patch (file not found): $AppSettingsPath"
        return
    }
    # บั๊กจริงที่เจอ (2026-08-25, ตอนทดสอบ failover installer patch): Get-Content ใน Windows
    # PowerShell 5.1 ไม่ได้ default เป็น UTF-8 - ไฟล์นี้ไม่มี BOM เลยถูกอ่านด้วย system codepage แทน
    # (mojibake) ทำให้ข้อความไทยใน appsettings.json (comment ของ AgentTray section) พังทุกครั้งที่ patch
    # มาตั้งแต่ก่อนหน้านี้แล้ว (ไม่กระทบ functionality เพราะไม่มีโค้ดไหนอ่าน comment นั้นจริง แต่ยังไงก็ควร
    # แก้) - ระบุ -Encoding utf8 ตรงๆ ที่ทั้ง Get-Content และ Set-Content (Set-Content ระบุไว้แล้วเดิม)
    $content = Get-Content -Raw -Encoding utf8 -Path $AppSettingsPath
    $patched = $content -replace '"BaseUrl"\s*:\s*"http://localhost:8787"', ('"BaseUrl": "' + $NewBaseUrl + '"')
    Set-Content -Path $AppSettingsPath -Value $patched -Encoding utf8 -NoNewline
    Write-Log "Patched BaseUrl in: $AppSettingsPath"
}

# แยกจาก Patch-BaseUrl โดยตั้งใจ (ไม่ generalize รวมกัน คนละ key) - เหมือนกันตรงที่ match แค่ placeholder
# ตัวเดียวที่ template appsettings.json ship มา ("FallbackBaseUrl": "" ว่างๆ) ไม่ใช่ generic key replace
# (idempotent-safe แบบเดียวกับ Patch-BaseUrl: reinstall ทับที่ patch ไปแล้วจะไม่ match ซ้ำ เงียบๆ ข้ามไป
# ไม่ throw - พฤติกรรมเดิมที่มีอยู่แล้วของ Patch-BaseUrl เช่นกัน ไม่ใช่ limitation ใหม่ที่เพิ่มเข้ามา)
function Patch-FallbackBaseUrl([string]$AppSettingsPath, [string]$NewFallbackBaseUrl) {
    if (-not (Test-Path $AppSettingsPath)) {
        Write-Log "SKIP fallback patch (file not found): $AppSettingsPath"
        return
    }
    $content = Get-Content -Raw -Encoding utf8 -Path $AppSettingsPath
    $patched = $content -replace '"FallbackBaseUrl"\s*:\s*""', ('"FallbackBaseUrl": "' + $NewFallbackBaseUrl + '"')
    Set-Content -Path $AppSettingsPath -Value $patched -Encoding utf8 -NoNewline
    Write-Log "Patched FallbackBaseUrl in: $AppSettingsPath"
}

# WP1 (2026-10-30, ดู docs/roadmap.md หัวข้อ "เครือข่ายและความปลอดภัย") - ดึง self-signed certificate
# ของ Server ผ่าน GET /security/certificate (ไม่มี auth - เป็น public key ล้วนๆ) แล้วติดตั้งลง
# LocalMachine\Root ของเครื่องนี้ เพื่อให้ Agent/AgentTray เชื่อถือ HTTPS ของ Server ได้ผ่าน trust store
# ปกติของ Windows (ไม่ต้อง pin thumbprint เอง) - ต้องทำตอน install เพราะ %ProgramData%/registry ที่เขียน
# ตอน runtime หลังจากนี้จะหายทุก reboot (disk freeze, Reboot Restore Rx) ส่วนตอน install จริงยังไม่ freeze
# ไม่ hard-fail ถ้าดึง/ติดตั้งไม่สำเร็จ (เช่น Server ยังไม่เปิดตอน install, หรือเป็น Server เวอร์ชันเก่าที่
# ยังไม่มี endpoint นี้) - Agent จะยังใช้ HTTP ได้ตามปกติ (Security:AllowHttp=true ฝั่ง Server ช่วง
# ย้ายระบบ) แค่ยังต่อ HTTPS ไม่ได้จนกว่าจะรัน setup-client.ps1 ซ้ำ (เช่น repair/reinstall) หรือติดตั้ง
# cert เองด้วยมือ
function Install-ServerCertificate([string]$ServerAddr, [string]$InstallDir) {
    try {
        $certUrl = "http://$ServerAddr/security/certificate"
        $tempCerPath = Join-Path $InstallDir "server-cert-download.cer"
        Invoke-WebRequest -Uri $certUrl -OutFile $tempCerPath -UseBasicParsing -TimeoutSec 10
        Import-Certificate -FilePath $tempCerPath -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null
        Remove-Item -Path $tempCerPath -Force -ErrorAction SilentlyContinue
        Write-Log "ติดตั้ง Server certificate ลง LocalMachine\Root สำเร็จ (จาก $certUrl)"
    }
    catch {
        Write-Log "ดึง/ติดตั้ง Server certificate ไม่สำเร็จ (ไม่ hard-fail - Agent จะใช้ HTTP ต่อไปจนกว่าจะแก้): $($_.Exception.Message)"
    }
}

# รหัสฉุกเฉิน TOTP (WP3-4, 2026-10-31) - patch เข้า Client\appsettings.json เท่านั้น (ClientTray ไม่ต้อง
# รู้ secret เลย - AgentTray ยิง POST ไปที่ Agent local API /emergency/verify แทน ให้ Agent เป็นคนตรวจ
# offline เอง) ว่าง = ข้ามไปเงียบๆ (เครื่องนั้นไม่มีฟีเจอร์นี้ ไม่ hard-fail การติดตั้ง) ไม่ idempotent-safe
# เหมือน Patch-BaseUrl ตรงที่ไม่ได้ match placeholder เดิมก่อนเขียนทับ (แทนที่ทั้งค่า "Secret": "..."
# เดิมไม่ว่าจะเป็นอะไรก็ตาม) - รองรับ repair/reinstall ด้วย secret ใหม่ได้โดยไม่ต้องสนใจค่าที่อยู่ก่อนหน้า
function Patch-EmergencyTotpSecret([string]$AppSettingsPath, [string]$Secret) {
    if (-not (Test-Path $AppSettingsPath)) {
        Write-Log "SKIP emergency secret patch (file not found): $AppSettingsPath"
        return
    }

    $content = Get-Content -Raw -Encoding utf8 -Path $AppSettingsPath
    $patched = $content -replace '("EmergencySettings"\s*:\s*\{[^}]*?"Secret"\s*:\s*)"[^"]*"', ('$1"' + $Secret + '"')
    Set-Content -Path $AppSettingsPath -Value $patched -Encoding utf8 -NoNewline
    Write-Log "Patched EmergencySettings:Secret in: $AppSettingsPath"
}

$newBaseUrl = "http://$ServerAddr"

# FALLBACKSERVERADDR ที่ WiX ส่งมาอาจเป็น ":8787" (blank IP + default port property) ถ้าครูไม่ได้กรอก
# อะไรไว้เลยที่ ServerConnDlg - ถือว่า "ไม่ได้ตั้งค่า fallback" ถ้า IP-part (ก่อน ':') ว่าง/เว้นวรรค
$fallbackIpPart = ($FallbackServerAddr -split ':', 2)[0]
$fallbackConfigured = -not [string]::IsNullOrWhiteSpace($fallbackIpPart)

Write-Log "==== setup-client.ps1 starting ===="
Write-Log "InstallDir=$InstallDir ServerAddr=$ServerAddr FallbackServerAddr=$FallbackServerAddr (configured: $fallbackConfigured)"

# 1) patch appsettings.json ของทั้ง Client (Agent Service) และ ClientTray (login window)
#    (service ถูกสร้างไปแล้วโดย WiX's declarative <ServiceInstall> ใน AgentExeComponent -
#    ไม่ต้อง sc.exe create ซ้ำที่นี่ ซ้ำแล้วจะ error "service already exists" เฉยๆ)
Patch-BaseUrl -AppSettingsPath (Join-Path $InstallDir "Client\appsettings.json") -NewBaseUrl $newBaseUrl
Patch-BaseUrl -AppSettingsPath (Join-Path $InstallDir "ClientTray\appsettings.json") -NewBaseUrl $newBaseUrl
# M1-6: Exam Shell อ่านค่าเดียวกันจาก ExamShell\appsettings.json (key เดียวกับ ClientTray)
Patch-BaseUrl -AppSettingsPath (Join-Path $InstallDir "ExamShell\appsettings.json") -NewBaseUrl $newBaseUrl

# รหัสฉุกเฉิน (WP3-4) - เฉพาะ Client (Agent Service) เท่านั้น ClientTray ไม่ต้องรู้ secret เลย (ดู
# comment เต็มบน Patch-EmergencyTotpSecret) ว่าง = ข้ามเงียบๆ
if (-not [string]::IsNullOrWhiteSpace($EmergencyTotpSecret)) {
    Patch-EmergencyTotpSecret -AppSettingsPath (Join-Path $InstallDir "Client\appsettings.json") -Secret $EmergencyTotpSecret
}
else {
    Write-Log "SKIP emergency secret patch (ไม่ได้ส่ง EMERGENCYTOTPSECRET มา) - เครื่องนี้จะไม่มีรหัสฉุกเฉินใช้งาน"
}

# 1.5) ติดตั้ง cert ของ Server ลง trust store (WP1) - ทำหลัง patch BaseUrl (ใช้ $ServerAddr ตัวเดียวกัน)
#      ไม่ว่า BaseUrl ที่ patch ไปจะเป็น http หรือ https ก็ตาม (เผื่ออนาคตสลับ newBaseUrl เป็น https
#      โดยไม่ต้องแก้จุดนี้) - ยิง HTTP ตรงๆ ไปที่ /security/certificate เสมอเพราะตอนนี้ย้ายระบบยังไม่เสร็จ
#      (Server:AllowHttp=true ค่าเริ่มต้น)
Install-ServerCertificate -ServerAddr $ServerAddr -InstallDir $InstallDir

# FallbackBaseUrl ใส่ทั้ง Client (Agent Service - poll/command channel) และ ClientTray (AgentTray's
# LoginWindow - teacher-login แบบ one-shot request) - เดิมตั้งใจใส่แค่ Client เท่านั้นเพราะคิดว่าคนละ
# scope กัน แต่พบจริงจาก field test (2026-08-25) ว่าครูล็อกอินดู status ไม่ได้เลยตลอดเวลาที่เครื่อง
# fallback อยู่ ทั้งที่ poll/command ใช้งานได้ปกติผ่าน fallback - LoginWindow.xaml.cs/ClientApiClient.cs
# แก้ให้ retry ไป FallbackBaseUrl เองแล้วถ้า primary "ต่อไม่ได้เลย" (ไม่ retry ถ้าแค่ credentials ผิด)
if ($fallbackConfigured) {
    $newFallbackBaseUrl = "http://$FallbackServerAddr"
    Patch-FallbackBaseUrl -AppSettingsPath (Join-Path $InstallDir "Client\appsettings.json") -NewFallbackBaseUrl $newFallbackBaseUrl
    Patch-FallbackBaseUrl -AppSettingsPath (Join-Path $InstallDir "ClientTray\appsettings.json") -NewFallbackBaseUrl $newFallbackBaseUrl
    Patch-FallbackBaseUrl -AppSettingsPath (Join-Path $InstallDir "ExamShell\appsettings.json") -NewFallbackBaseUrl $newFallbackBaseUrl
}
else {
    Write-Log "SKIP fallback patch (not configured)"
}

# 2) ตั้งค่า recovery แล้วค่อย start เป็นลำดับสุดท้าย
#
# ปรับ 2026-08-31 (จาก config review) - ค่าเดิมคือ `reset= 86400 actions= restart/0/restart/0/restart/0`
# ซึ่งมีปัญหาจริง 2 ข้อในสถานการณ์ใช้งานของห้องนี้:
#
#   1. reset= 86400 (1 วัน) + 3 action = ถ้า service ล้ม 3 ครั้งภายในวันเดียวกัน ครั้งที่ 4
#      เป็นต้นไปในวันนั้น Windows จะ "ไม่ทำอะไรเลย" - เครื่องนั้นจะไม่มี Agent ไปตลอดทั้งวัน
#      จนกว่าจะมีคนไปสั่ง start เอง ซึ่งไม่มีใครรู้ว่าต้องไป และนักเรียนที่ทำให้มันล้มซ้ำๆ ได้
#      3 ครั้งก็จะได้เครื่องที่ไม่มีการควบคุมไปฟรีๆ ทั้งวัน
#      -> ลด reset เหลือ 1 ชั่วโมง: ตัวนับล้างตัวเองบ่อยพอที่จะไม่มีวัน "หมดสิทธิ์ restart"
#
#   2. restart/0 ทั้ง 3 ครั้ง = ถ้า Agent crash ตั้งแต่ startup (เช่น config พัง, DB lock)
#      มันจะวน crash-restart รัวๆ ทันทีติดกัน 3 รอบภายในเสี้ยววินาที กิน CPU และทำให้ Event Log
#      เต็มไปด้วย error ชุดเดียวกัน โดยไม่ได้เพิ่มโอกาสสำเร็จเลย
#      -> ไล่ระดับ 5 วิ / 15 วิ / 60 วิ: ครั้งแรกเร็วพอสำหรับ crash ชั่วคราว (ซึ่งเป็นเคสส่วนใหญ่)
#         ครั้งหลังๆ ให้เวลาสิ่งที่ทำให้ crash (ไฟล์ถูก lock, เครือข่ายยังไม่พร้อมตอนบูต) คลี่คลาย
#
# `sc failureflag 1` = ให้ recovery action ทำงานกับการหยุดแบบ "ไม่ crash" ด้วย (service exit
# ด้วย error code เอง) ค่า default คือ 0 ซึ่งครอบคลุมแค่ process ตายผิดปกติจริงๆ เท่านั้น
# หมายเหตุ: `net stop` / `sc stop` แบบตั้งใจยังคงไม่ถูกนับเป็น failure ไม่ว่าจะตั้ง flag นี้หรือไม่ -
# กรณีนั้นเป็นหน้าที่ของ tamper watchdog (agent-watchdog.ps1) ที่จะเห็นว่า service ไม่ Running
& sc.exe failure OnionAgent reset= 3600 actions= restart/5000/restart/15000/restart/60000 | ForEach-Object { Write-Log "sc failure: $_" }
& sc.exe failureflag OnionAgent 1 | ForEach-Object { Write-Log "sc failureflag: $_" }
& sc.exe start OnionAgent | ForEach-Object { Write-Log "sc start: $_" }

# 3) ถ้ากรอก uninstall password ไว้ (ไม่ได้ skip) - hash แล้วเก็บลง guard file
if ($UninstallPassword.Trim() -ne "") {
    $salt = (Get-Date -Format "yyyyMMddHHmmss") + "-" + (Get-Random -Maximum 2147483647) + "-" + (Get-Random -Maximum 2147483647)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($salt + $UninstallPassword)
    $hashBytes = $sha256.ComputeHash($bytes)
    $hash = [System.BitConverter]::ToString($hashBytes).Replace("-", "").ToLowerInvariant()

    $guard = [PSCustomObject]@{ salt = $salt; hash = $hash }
    $guardPath = Join-Path $InstallDir "uninstall-guard.json"
    ($guard | ConvertTo-Json -Compress) | Set-Content -Path $guardPath -Encoding utf8 -NoNewline
    Write-Log "Uninstall guard written: $guardPath"
}

# 3.5) สิทธิ์ ultravnc.ini (แก้ช่องโหว่จาก audit 2026-08-31)
#      AgentTray รันเป็น user ธรรมดา ต้องเขียน ultravnc.ini ทับทุกครั้งที่เปิด VNC session
#      เดิมแก้ด้วยการให้ Users มี Full Control ทั้งโฟลเดอร์ ClientTray (ดู .wxs) ซึ่งเปิดให้
#      นักเรียนเขียนทับ AgentTray.exe / winvnc.exe ได้ด้วย - ตอนนี้ให้สิทธิ์เจาะจงแทน:
#        WD/AD = เขียน/ต่อท้ายเนื้อไฟล์ (พอสำหรับ File.WriteAllText และ createpassword.exe)
#        WA/WEA = เขียน attribute (บาง API ต้องใช้ตอน truncate)
#        RX = อ่าน/รัน
#      ไม่มี D (delete) โดยตั้งใจ - ถ้าลบไฟล์นี้ได้ นักเรียนจะสร้างใหม่เองแล้วกลายเป็น owner
#      ที่มี Full Control ผ่าน CREATOR OWNER ACE ของ Program Files ซึ่งย้อนกลับไปปัญหาเดิม
$vncBundleDir = Join-Path $InstallDir "ClientTray\VncBundle"
$vncIniPath = Join-Path $vncBundleDir "ultravnc.ini"
if (Test-Path $vncBundleDir) {
    if (-not (Test-Path $vncIniPath)) {
        # สร้างไฟล์เปล่าไว้ก่อน - AgentTray จะเขียนทับด้วยเนื้อหาจริง (WriteBaseIni) ทุกครั้งที่
        # เปิด session อยู่แล้ว ที่นี่แค่ต้องการ "ไฟล์ที่มีอยู่จริง" เพื่อให้ ACL ระดับไฟล์ผูกได้
        New-Item -ItemType File -Path $vncIniPath -Force | Out-Null
        Write-Log "สร้าง ultravnc.ini เปล่าไว้เพื่อผูก ACL"
    }
    # *S-1-5-32-545 = BUILTIN\Users (ใช้ SID ไม่ใช่ชื่อ เพราะชื่อกลุ่มเปลี่ยนตามภาษาของ Windows)
    & icacls.exe "$vncIniPath" /grant "*S-1-5-32-545:(RX,WD,AD,WA,WEA)" /C /Q 2>&1 |
        ForEach-Object { Write-Log "icacls ini: $_" }

    # ล้าง Full Control ที่ build เก่าเคยให้ไว้ทั้งโฟลเดอร์ออก - upgrade ทับอย่างเดียวไม่ลบ ACE เดิม
    # ให้ (MSI ไม่ track ACL ที่ util:PermissionEx เคยเขียนไว้) เครื่องที่เคยติดตั้ง build ก่อนหน้า
    # จะยังมีช่องโหว่เดิมค้างอยู่ตลอดไปถ้าไม่ล้างตรงนี้
    & icacls.exe (Join-Path $InstallDir "ClientTray") /remove:g "*S-1-5-32-545" /T /C /Q 2>&1 |
        ForEach-Object { Write-Log "icacls cleanup: $_" }
    # ต้อง re-grant หลัง /remove:g เพราะบรรทัดบนลบ ACE ของ Users ทิ้งทั้ง tree รวมถึงตัวที่เพิ่งให้ไป
    & icacls.exe "$vncIniPath" /grant "*S-1-5-32-545:(RX,WD,AD,WA,WEA)" /C /Q 2>&1 |
        ForEach-Object { Write-Log "icacls ini re-grant: $_" }
}
else {
    Write-Log "ไม่พบ $vncBundleDir - ข้ามการตั้ง ACL ของ ultravnc.ini"
}

# 3.7) ล็อก Tailscale ตั้งแต่ตอนติดตั้ง ถ้าเครื่องนี้ใช้เส้นทางสำรอง (เพิ่ม 2026-08-31)
#
# เดิม policy นี้ถูกตั้งจาก runtime เท่านั้น (ครูสั่ง SetTailscaleLockdown จาก Console) ซึ่งเขียนลง
# HKLM\SOFTWARE\Policies\Tailscale - อยู่บนไดรฟ์ที่ Reboot Restore Rx freeze ไว้ ผลคือ "ล็อกแล้ว"
# กลับมาเป็น "ไม่ล็อก" เองทุกครั้งที่ reboot โดยไม่มีอะไรบอก และนักเรียนกลับมา disconnect Tailscale
# ทิ้งได้อีกครั้ง = fallback ตายเงียบๆ
#
# ตั้งที่นี่แทน policy จึงติดไปกับ baseline และกลับมาเป็น "ล็อก" ทุกครั้งที่ restore ซึ่งเป็นสถานะที่
# ต้องการอยู่แล้วบนเครื่องนักเรียน ครูยังสั่งปลดล็อกชั่วคราวจาก Console ได้เหมือนเดิม (แค่จะกลับมา
# ล็อกอีกครั้งหลัง reboot ซึ่งถูกต้องสำหรับเครื่อง lab)
#
# ทำเฉพาะเมื่อกรอก fallback address ไว้จริง - โรงเรียนที่ไม่ได้ใช้ Tailscale ไม่ควรโดนตั้ง policy
# ให้โดยไม่ได้ขอ
if ($fallbackConfigured) {
    $lockdownScript = Join-Path $InstallDir "CustomActions\set-tailscale-lockdown.ps1"
    if (Test-Path $lockdownScript) {
        try {
            & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $lockdownScript 2>&1 |
                ForEach-Object { Write-Log "tailscale-lockdown: $_" }
            Write-Log "set-tailscale-lockdown.ps1 exit code: $LASTEXITCODE"
        }
        catch {
            # ไม่ hard-fail: ล็อกไม่ได้ก็ยังใช้งาน Tailscale ได้ตามปกติ แค่ไม่ได้กันนักเรียนกดปิด
            Write-Log "ล็อก Tailscale ตอนติดตั้งไม่สำเร็จ: $($_.Exception.Message)"
        }
    }
    else {
        Write-Log "ไม่พบ $lockdownScript - ข้ามการล็อก Tailscale"
    }
}
else {
    Write-Log "ไม่ได้ตั้งค่า fallback - ข้ามการล็อก Tailscale (เครื่องนี้ไม่ได้ใช้เส้นทางสำรอง)"
}

# 4) ติดตั้ง tamper watchdog (Scheduled Task + wd.key + ACL) - ต้องทำ "หลัง" sc start เพราะ
#    watchdog เริ่มตรวจทันทีที่ลงทะเบียนเสร็จ ถ้าลงก่อน start มันอาจเจอ SERVICE_NOT_RUNNING
#    ตั้งแต่รอบแรก (ซึ่ง maintenance ticket ที่ MSI ออกไว้กันอยู่แล้ว แต่ไม่มีเหตุผลจะเสี่ยง)
$watchdogScript = Join-Path $InstallDir "CustomActions\install-watchdog.ps1"
if (Test-Path $watchdogScript) {
    try {
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $watchdogScript -InstallDir $InstallDir 2>&1 |
            ForEach-Object { Write-Log "watchdog: $_" }
        Write-Log "install-watchdog.ps1 exit code: $LASTEXITCODE"
    }
    catch {
        # ไม่ hard-fail ทั้ง install เพราะ watchdog ล้มเหลว - Agent เองจะพยายามสร้าง task ซ้ำ
        # ทุก 1 นาทีอยู่แล้ว (TamperProtectionService) ให้โอกาสมันซ่อมเองดีกว่า block การติดตั้ง
        Write-Log "เรียก install-watchdog.ps1 ไม่สำเร็จ: $($_.Exception.Message) - Agent จะพยายามสร้าง task เองภายหลัง"
    }
}
else {
    Write-Log "ไม่พบ $watchdogScript - ข้ามการติดตั้ง watchdog"
}

Write-Log "==== setup-client.ps1 done ===="
exit 0
