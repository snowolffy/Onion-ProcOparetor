// สร้าง docs/images/README.md (เช็กลิสต์ภาพที่ต้องถ่าย) จาก marker <!-- ภาพ: ... --> ใน docs/0X-*.md
const fs = require('fs'); const path = require('path');
const docsDir = process.argv[2];
const files = ['01-system-architecture.md', '02-components-and-data.md', '03-user-manual.md'];
const shots = new Map();
files.forEach((f, di) => {
  let n = 0; let section = '';
  for (const l of fs.readFileSync(path.join(docsDir, f), 'utf8').split('\n')) {
    const h = l.match(/^#{2,3}\s+(.*)$/); if (h) section = h[1];
    if (!l.startsWith('<!-- ภาพ:')) continue;
    n++;
    const [file, caption, how] = l.replace(/^<!-- ภาพ:\s*/, '').replace(/\s*-->$/, '').split('|').map((x) => x.trim());
    if (!shots.has(file)) shots.set(file, { caption, how, used: [] });
    shots.get(file).used.push(`ภาพที่ ${di + 1}.${n} (${section})`);
  }
});
const imgDir = path.join(docsDir, 'images');
const rows = [...shots.entries()].sort(([a], [b]) => a.localeCompare(b));
const done = rows.filter(([f]) => fs.existsSync(path.join(imgDir, f))).length;
let md = `# ภาพประกอบเอกสาร: เช็กลิสต์ถ่ายภาพ

ถ่ายแล้ว **${done} / ${rows.length}** ภาพ

## วิธีใช้

1. ถ่ายภาพตามรายการด้านล่าง แล้ว **ตั้งชื่อไฟล์ตามคอลัมน์ "ชื่อไฟล์" ให้ตรงทุกตัวอักษร**
2. วางไฟล์ไว้ในโฟลเดอร์นี้ (\`docs/images/\`)
3. รัน \`tools/docs-word/build.ps1\` เพื่อสร้างไฟล์ Word ใหม่ ภาพจะเข้าไปแทนกรอบให้เอง กรอบไหนยังไม่มีภาพจะคงเป็นกรอบไว้

## ข้อแนะนำ

- ภาพหน้าจอใช้ **PNG** (Win+Shift+S แล้วบันทึก) ภาพถ่ายของจริงใช้ **JPG** ตามนามสกุลในรายการ
- จับเฉพาะหน้าต่างโปรแกรม ไม่ต้องเอา taskbar และใช้ธีมสว่างของ Console ให้เข้ากับเอกสาร
- **ห้ามมีข้อมูลจริงของนักเรียน** ได้แก่ ชื่อ รหัสนักเรียน และรหัสผ่าน ให้ใช้บัญชีทดสอบหรือรอบสอบทดลอง
- ภาพเดียวกันที่ใช้หลายที่ถ่ายครั้งเดียวพอ (ดูคอลัมน์ "ใช้ที่")

## รายการภาพ

| | ชื่อไฟล์ | ภาพ | วิธีถ่าย | ใช้ที่ |
|---|---|---|---|---|
`;
for (const [f, s] of rows) {
  md += `| ${fs.existsSync(path.join(imgDir, f)) ? '✅' : '⬜'} | \`${f}\` | ${s.caption} | ${s.how} | ${s.used.join('<br>')} |\n`;
}
fs.writeFileSync(path.join(imgDir, 'README.md'), md);
console.log('checklist', rows.length, 'shots,', done, 'done');
