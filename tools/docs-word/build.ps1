# สร้างเอกสาร Word 3 ไฟล์ใน docs/word จาก docs/0X-*.md (ธีม OnionProcOparetor) + อัปเดตเช็กลิสต์ docs/images/README.md
# ครั้งแรก: รัน `npm install` ในโฟลเดอร์นี้ก่อน
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$repo = Resolve-Path (Join-Path $here '..\..')
$docs = Join-Path $repo 'docs'
$logo = Join-Path $repo 'src\OnionProcOparetor.Console\Theme\logo.png'
$diag = Join-Path $here 'diagrams'
New-Item -ItemType Directory -Force (Join-Path $docs 'word'), (Join-Path $docs 'images') | Out-Null
Push-Location $here
try {
    # อาร์กิวเมนต์สุดท้าย = เลขแผนภาพ mermaid ตัวแรกของเอกสารนั้น (diagrams\diagN.png)
    node build.js (Join-Path $docs '01-system-architecture.md') (Join-Path $docs 'word\01-สถาปัตยกรรมระบบ.docx') $logo $diag 1
    node build.js (Join-Path $docs '02-components-and-data.md') (Join-Path $docs 'word\02-องค์ประกอบและการจัดการข้อมูล.docx') $logo $diag 3
    node build.js (Join-Path $docs '03-user-manual.md') (Join-Path $docs 'word\03-คู่มือการใช้งาน.docx') $logo $diag 4
    node checklist.js $docs
} finally { Pop-Location }
