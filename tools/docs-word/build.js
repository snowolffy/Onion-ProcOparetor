// แปลง docs/0X-*.md → .docx ด้วยธีมของโปรแกรม (OnionProcOparetor.UI/Theme)
const fs = require('fs');
const path = require('path');
const d = require('docx');
const {
  Document, Packer, Paragraph, TextRun, Table, TableRow, TableCell, WidthType, ShadingType,
  BorderStyle, AlignmentType, HeadingLevel, ImageRun, Header, Footer, PageNumber, PageBreak,
  LevelFormat, TableOfContents, TabStopType,
} = d;

const [, , mdPath, outPath, logoPath, diagDir, startDiagStr] = process.argv;
let diagIdx = parseInt(startDiagStr, 10);

// ---- theme tokens (Colors.Light.xaml / Accent.Light.xaml) ----
const C = {
  text: '1F2430', text2: '6B7280', accent: 'F5A623', accentDark: 'D6890F', accentText: 'B4740C',
  sidebar: '241E1A', sidebarText: 'F1EAE3', sidebarText2: 'A89A8C', border: 'B4BAC5',
  sunken: 'E7E9EE', bg: 'F1F2F5', raised: 'FAFBFC', accentTint: 'FFF4E0',
};
const FONT = { ascii: 'Segoe UI', hAnsi: 'Segoe UI', cs: 'Leelawadee UI', eastAsia: 'Leelawadee UI' };
const MONO = { ascii: 'Consolas', hAnsi: 'Consolas', cs: 'Leelawadee UI', eastAsia: 'Leelawadee UI' };
const CONTENT_W = 11906 - 2 * 1300;

const md = fs.readFileSync(mdPath, 'utf8').replace(/\r/g, '');
const lines = md.split('\n');

// ---- metadata ----
const title = lines[0].replace(/^#\s+/, '');
const meta = {};
for (const l of lines.slice(1, 8)) {
  const m = l.match(/^\*\*(.+?):\*\*\s*(.+)$/);
  if (m) meta[m[1]] = m[2];
}
const [docNo, docName] = title.split(':').map((s) => s.trim());

// ---- inline markdown → runs ----
function runs(text, base = {}) {
  const out = [];
  text = text.replace(/\[([^\]]+)\]\([^)]+\)/g, '$1').replace(/\\\|/g, '|');
  const re = /(\*\*[^*]+\*\*|`[^`]+`|\*[^*\s][^*]*\*)/g;
  let last = 0, m;
  const push = (t, o) => { if (t) out.push(new TextRun({ text: t, font: FONT, ...base, ...o })); };
  while ((m = re.exec(text))) {
    push(text.slice(last, m.index), {});
    const tok = m[0];
    if (tok.startsWith('**')) push(tok.slice(2, -2), { bold: true });
    else if (tok.startsWith('`')) push(tok.slice(1, -1), { font: MONO, color: base.color === C.sidebarText ? C.accent : C.accentText, size: (base.size || 21) - 2 });
    else push(tok.slice(1, -1), { italics: true });
    last = m.index + tok.length;
  }
  push(text.slice(last), {});
  return out;
}

const P = (children, opts = {}) => new Paragraph({ children, spacing: { after: 120, line: 300 }, ...opts });

// ---- image size from PNG header ----
function pngSize(file) {
  const b = fs.readFileSync(file);
  return { w: b.readUInt32BE(16), h: b.readUInt32BE(20) };
}
function imagePara(file, maxW, maxH) {
  const { w, h } = pngSize(file);
  let sw = maxW, sh = (h * maxW) / w;
  if (sh > maxH) { sh = maxH; sw = (w * maxH) / h; }
  return new Paragraph({
    alignment: AlignmentType.CENTER, spacing: { before: 120, after: 200 },
    children: [new ImageRun({ type: 'png', data: fs.readFileSync(file), transformation: { width: Math.round(sw), height: Math.round(sh) } })],
  });
}

// ---- table ----
const cellBorder = { style: BorderStyle.SINGLE, size: 4, color: C.border };
const borders = { top: cellBorder, bottom: cellBorder, left: cellBorder, right: cellBorder };
function splitRow(l) {
  return l.trim().replace(/^\|/, '').replace(/\|$/, '').split(/(?<!\\)\|/).map((s) => s.trim());
}
function table(rowsRaw) {
  const header = splitRow(rowsRaw[0]);
  const body = rowsRaw.slice(2).map(splitRow);
  const n = header.length;
  const len = (s) => Math.min(60, Math.max(4, s.replace(/[*`]/g, '').length));
  const weights = header.map((h, i) => Math.max(len(h), ...body.map((r) => len(r[i] || ''))));
  const minW = 900;
  const tot = weights.reduce((a, b) => a + b, 0);
  let widths = weights.map((w) => Math.max(minW, Math.round((w / tot) * CONTENT_W)));
  const scale = CONTENT_W / widths.reduce((a, b) => a + b, 0);
  widths = widths.map((w) => Math.floor(w * scale));
  widths[n - 1] += CONTENT_W - widths.reduce((a, b) => a + b, 0);
  const centerCol = header.map((_, i) => body.every((r) => /^(✓|อ่านอย่างเดียว|✓ \(.*\)|)$/.test(r[i] || '')) && body.some((r) => r[i] === '✓'));
  const mkCell = (txt, i, isHead, stripe) => new TableCell({
    width: { size: widths[i], type: WidthType.DXA },
    borders,
    shading: { type: ShadingType.CLEAR, color: 'auto', fill: isHead ? C.sidebar : stripe ? C.raised : 'FFFFFF' },
    margins: { top: 70, bottom: 70, left: 110, right: 110 },
    children: [new Paragraph({
      alignment: centerCol[i] ? AlignmentType.CENTER : AlignmentType.LEFT,
      spacing: { after: 0, line: 276 },
      children: runs(txt, isHead ? { bold: true, color: C.sidebarText, size: 20 } : { size: 20, color: C.text }),
    })],
  });
  return new Table({
    width: { size: CONTENT_W, type: WidthType.DXA },
    columnWidths: widths,
    rows: [
      new TableRow({ tableHeader: true, children: header.map((h, i) => mkCell(h, i, true)) }),
      ...body.map((r, ri) => new TableRow({ cantSplit: true, children: header.map((_, i) => mkCell(r[i] || '', i, false, ri % 2 === 1)) })),
    ],
  });
}


// ---- ภาพประกอบ: มีไฟล์ใน docs/images = ใส่ภาพ, ไม่มี = กรอบให้ถ่ายมาใส่ ----
const IMG_DIR = path.join(path.dirname(mdPath), 'images');
const docDigit = (docNo.match(/\d+/) || ['0'])[0];
let figNo = 0;
function imgSize(file) {
  const b = fs.readFileSync(file);
  if (b[0] === 0x89) return { w: b.readUInt32BE(16), h: b.readUInt32BE(20), type: 'png' };
  let o = 2;
  while (o < b.length) {
    const mk = b[o + 1]; const len = b.readUInt16BE(o + 2);
    if (mk >= 0xC0 && mk <= 0xCF && mk !== 0xC4 && mk !== 0xC8 && mk !== 0xCC) return { h: b.readUInt16BE(o + 5), w: b.readUInt16BE(o + 7), type: 'jpg' };
    o += 2 + len;
  }
  throw new Error('unknown image ' + file);
}
function figure(file, caption, how) {
  figNo++;
  const out = [];
  const full = path.join(IMG_DIR, file);
  if (fs.existsSync(full)) {
    const { w, h, type } = imgSize(full);
    let sw = 600, sh = (h * 600) / w;
    if (sh > 560) { sh = 560; sw = (w * 560) / h; }
    out.push(new Paragraph({ alignment: AlignmentType.CENTER, keepNext: true, spacing: { before: 160, after: 60 },
      children: [new ImageRun({ type, data: fs.readFileSync(full), transformation: { width: Math.round(sw), height: Math.round(sh) } })] }));
  } else {
    const dash = { style: BorderStyle.DASHED, size: 12, color: C.accentDark };
    const W = Math.round(CONTENT_W * 0.86);
    out.push(new Paragraph({ spacing: { before: 120, after: 0 }, keepNext: true, children: [] }));
    out.push(new Table({
      width: { size: W, type: WidthType.DXA }, columnWidths: [W], alignment: AlignmentType.CENTER,
      rows: [new TableRow({ cantSplit: true, height: { value: 2900, rule: 'atLeast' }, children: [new TableCell({
        width: { size: W, type: WidthType.DXA }, verticalAlign: 'center',
        shading: { type: ShadingType.CLEAR, fill: 'FFF9EE', color: 'auto' },
        borders: { top: dash, bottom: dash, left: dash, right: dash },
        margins: { top: 200, bottom: 200, left: 400, right: 400 },
        children: [
          new Paragraph({ alignment: AlignmentType.CENTER, keepNext: true, spacing: { after: 100 }, children: [
            new TextRun({ text: 'ใส่ภาพ  ', font: FONT, size: 22, bold: true, color: C.accentText }),
            new TextRun({ text: file, font: MONO, size: 20, color: C.accentText }) ] }),
          new Paragraph({ alignment: AlignmentType.CENTER, keepNext: true, spacing: { after: 0, line: 300 },
            children: [new TextRun({ text: how, font: FONT, size: 19, color: C.text2 })] }),
        ] })] })],
    }));
  }
  out.push(new Paragraph({ alignment: AlignmentType.CENTER, spacing: { before: 80, after: 220 }, children: [
    new TextRun({ text: `ภาพที่ ${docDigit}.${figNo}  `, font: FONT, size: 19, bold: true, color: C.accentText }),
    new TextRun({ text: caption, font: FONT, size: 19, color: C.text2 }) ] }));
  return out;
}

// ---- body ----
const body = [];
const tocEntries = [];
let numInstance = 0;
let i = 1;
// ข้ามส่วนหัว (metadata / ลิงก์เอกสารชุดนี้) จนถึง --- แรก
while (i < lines.length && lines[i].trim() !== '---') i++;
i++;
let lastWasNumbered = false;
while (i < lines.length) {
  const l = lines[i];
  const t = l.trim();
  if (t === '' || t === '---') { if (t === '---') lastWasNumbered = false; i++; continue; }

  if (t === '## สารบัญ') { // แทนด้วย TOC ของ Word ที่หน้าปก
    i++; while (i < lines.length && lines[i].trim() !== '---') i++; continue;
  }
  if (t.startsWith('<!-- ภาพ:')) {
    const [file, caption, how] = t.replace(/^<!-- ภาพ:\s*/, '').replace(/\s*-->$/, '').split('|').map((x) => x.trim());
    body.push(...figure(file, caption, how));
    i++; continue;
  }
  if (t.startsWith('```')) {
    const lang = t.slice(3).trim(); const code = []; i++;
    while (i < lines.length && !lines[i].trim().startsWith('```')) code.push(lines[i++]);
    i++;
    if (lang === 'mermaid') {
      body.push(imagePara(path.join(diagDir, `diag${diagIdx++}.png`), (diagIdx === 5 ? 260 : 600), (diagIdx === 5 ? 620 : 860)));
    } else {
      for (const c of code) body.push(P([new TextRun({ text: c || ' ', font: MONO, size: 18 })], { shading: { type: ShadingType.CLEAR, fill: C.bg, color: 'auto' }, spacing: { after: 0 } }));
    }
    continue;
  }
  let m;
  if ((m = t.match(/^(#{2,4})\s+(.*)$/))) {
    const lvl = m[1].length;
    const text = m[2];
    if (lvl === 2 && /^(ส่วนที่|\d+\.)/.test(text) && body.length > 0 && /^ส่วนที่/.test(text)) body.push(new Paragraph({ children: [new PageBreak()] }));
    body.push(new Paragraph({
      heading: lvl === 2 ? HeadingLevel.HEADING_1 : lvl === 3 ? HeadingLevel.HEADING_2 : HeadingLevel.HEADING_3,
      children: lvl <= 3 ? [new d.Bookmark({ id: `h${tocEntries.length}`, children: runs(text) })] : runs(text),
    }));
    if (lvl <= 3) tocEntries.push({ lvl, text, id: `h${tocEntries.length}` });
    i++; continue;
  }
  if (t.startsWith('|')) {
    const rows = [];
    while (i < lines.length && lines[i].trim().startsWith('|')) rows.push(lines[i++]);
    body.push(table(rows));
    body.push(new Paragraph({ spacing: { after: 60 }, children: [] }));
    continue;
  }
  if (t.startsWith('>')) {
    const q = [];
    while (i < lines.length && lines[i].trim().startsWith('>')) q.push(lines[i++].trim().replace(/^>\s?/, ''));
    for (const [qi, ql] of q.entries()) {
      body.push(new Paragraph({
        children: runs(ql, { color: C.text }),
        shading: { type: ShadingType.CLEAR, fill: C.accentTint, color: 'auto' },
        border: { left: { style: BorderStyle.SINGLE, size: 24, color: C.accent, space: 8 } },
        indent: { left: 200, right: 120 },
        spacing: { before: qi === 0 ? 80 : 0, after: qi === q.length - 1 ? 160 : 0, line: 300 },
      }));
    }
    continue;
  }
  if ((m = l.match(/^(\s*)([-*]|\d+\.)\s+(.*)$/))) {
    const level = Math.min(2, Math.floor(m[1].length / 2));
    const numbered = /\d+\./.test(m[2]);
    if (numbered && level === 0 && (!lastWasNumbered || m[2] === '1.')) numInstance++;
    if (numbered && level === 0) lastWasNumbered = true;
    body.push(new Paragraph({
      numbering: numbered ? { reference: 'num', level, instance: numInstance } : { reference: 'bul', level },
      spacing: { after: 60, line: 300 },
      children: runs(m[3]),
    }));
    i++; continue;
  }
  if (/^\s{2,}\S/.test(l)) { // บรรทัดต่อของรายการ (ย่อหน้าเข้า) ไม่ตัดลำดับเลข
    body.push(P(runs(t), { indent: { left: 420 }, spacing: { after: 80, line: 300 } }));
    i++; continue;
  }
  lastWasNumbered = false;
  body.push(P(runs(t)));
  i++;
}

// ---- cover ----
const band = (children, opts = {}) => new Paragraph({
  children, shading: { type: ShadingType.CLEAR, fill: C.sidebar, color: 'auto' },
  indent: { left: -1300 + 200, right: -1300 + 200 }, ...opts,
});
const cover = [
  new Paragraph({ spacing: { before: 1200, after: 300 }, alignment: AlignmentType.LEFT,
    children: [new ImageRun({ type: 'png', data: fs.readFileSync(logoPath), transformation: { width: 96, height: 96 } })] }),
  new Paragraph({ spacing: { after: 80 }, children: [new TextRun({ text: 'OnionProcOparetor', font: FONT, size: 28, bold: true, color: C.accentText })] }),
  new Paragraph({ spacing: { after: 400 }, children: [new TextRun({ text: 'ระบบควบคุมห้องปฏิบัติการคอมพิวเตอร์', font: FONT, size: 24, color: C.text2 })] }),
  new Table({
    width: { size: CONTENT_W, type: WidthType.DXA },
    columnWidths: [CONTENT_W],
    rows: [new TableRow({ children: [new TableCell({
      width: { size: CONTENT_W, type: WidthType.DXA },
      shading: { type: ShadingType.CLEAR, fill: C.sidebar, color: 'auto' },
      margins: { top: 320, bottom: 320, left: 360, right: 360 },
      borders: {
        top: { style: BorderStyle.NONE, size: 0, color: 'FFFFFF' }, left: { style: BorderStyle.NONE, size: 0, color: 'FFFFFF' },
        right: { style: BorderStyle.NONE, size: 0, color: 'FFFFFF' }, bottom: { style: BorderStyle.SINGLE, size: 36, color: C.accent },
      },
      children: [
        new Paragraph({ spacing: { after: 60 }, children: [new TextRun({ text: docNo, font: FONT, size: 26, color: C.accent, bold: true })] }),
        new Paragraph({ spacing: { after: 0 }, children: [new TextRun({ text: docName, font: FONT, size: 52, color: C.sidebarText, bold: true })] }),
      ],
    })] })],
  }),
  new Paragraph({ spacing: { before: 600, after: 60 }, children: [new TextRun({ text: 'เวอร์ชันที่อ้างอิง: ', font: FONT, size: 22, color: C.text2 }), new TextRun({ text: meta['เวอร์ชันที่อ้างอิง'] || '', font: FONT, size: 22, color: C.text })] }),
  ...(meta['ผู้อ่าน'] ? [new Paragraph({ spacing: { after: 60 }, children: [new TextRun({ text: 'ผู้อ่าน: ', font: FONT, size: 22, color: C.text2 }), new TextRun({ text: meta['ผู้อ่าน'], font: FONT, size: 22, color: C.text })] })] : []),
  new Paragraph({ spacing: { after: 60 }, children: [new TextRun({ text: 'จัดทำ: ', font: FONT, size: 22, color: C.text2 }), new TextRun({ text: 'ธันวาคม 2569', font: FONT, size: 22, color: C.text })] }),
  new Paragraph({ spacing: { before: 1400 }, children: [new TextRun({ text: 'เอกสารชุดนี้', font: FONT, size: 20, bold: true, color: C.text2 })] }),
  ...['เอกสารที่ 1: สถาปัตยกรรมระบบ', 'เอกสารที่ 2: องค์ประกอบของระบบและการจัดการข้อมูล', 'เอกสารที่ 3: คู่มือการใช้งาน'].map((s) =>
    new Paragraph({ spacing: { after: 20 }, children: [new TextRun({ text: (s.startsWith(docNo) ? '▸ ' : '   ') + s, font: FONT, size: 20, color: s.startsWith(docNo) ? C.accentText : C.text2, bold: s.startsWith(docNo) })] })),
  new Paragraph({ children: [new PageBreak()] }),
  new Paragraph({ spacing: { after: 200 }, border: { bottom: { style: BorderStyle.SINGLE, size: 12, color: C.accent, space: 4 } },
    children: [new TextRun({ text: 'สารบัญ', font: FONT, size: 36, bold: true, color: C.text })] }),
  ...tocEntries.map((e) => new Paragraph({
    spacing: { before: e.lvl === 2 ? 100 : 0, after: 30 },
    indent: { left: e.lvl === 2 ? 0 : 400 },
    children: [new d.InternalHyperlink({ anchor: e.id, children: [new TextRun({ text: e.text.replace(/[*`]/g, ''), font: FONT,
      size: e.lvl === 2 ? 22 : 20, bold: e.lvl === 2, color: e.lvl === 2 ? C.text : C.text2 })] }),
      new TextRun({ text: '	', font: FONT, size: e.lvl === 2 ? 22 : 20, color: C.border }),
      new d.PageReference(e.id, { hyperlink: true }),
    ],
    tabStops: [{ type: TabStopType.RIGHT, position: CONTENT_W, leader: 'dot' }],
  })),
  new Paragraph({ children: [new PageBreak()] }),
];

const heading = (size, color, before, after, border) => ({
  run: { font: FONT, size, bold: true, color },
  paragraph: { spacing: { before, after }, keepNext: true, keepLines: true, ...(border ? { border } : {}) },
});

const doc = new Document({
  features: { updateFields: true },
  creator: 'OnionProcOparetor', title: `${docNo}: ${docName}`,

  styles: {
    default: { document: { run: { font: FONT, size: 21, color: C.text } } },
    paragraphStyles: [
      { id: 'Heading1', name: 'Heading 1', basedOn: 'Normal', next: 'Normal', quickFormat: true,
        ...heading(32, C.text, 360, 160, { bottom: { style: BorderStyle.SINGLE, size: 12, color: C.accent, space: 4 } }), },
      { id: 'Heading2', name: 'Heading 2', basedOn: 'Normal', next: 'Normal', quickFormat: true, ...heading(26, C.accentText, 280, 120) },
      { id: 'Heading3', name: 'Heading 3', basedOn: 'Normal', next: 'Normal', quickFormat: true, ...heading(22, C.text, 200, 80) },
    ],
  },
  numbering: {
    config: [
      { reference: 'bul', levels: [0, 1, 2].map((lv) => ({ level: lv, format: LevelFormat.BULLET, text: ['●', '○', '▪'][lv], alignment: AlignmentType.LEFT,
        style: { paragraph: { indent: { left: 400 + lv * 360, hanging: 260 } }, run: { color: C.accentDark, size: 14 } } })) },
      { reference: 'num', levels: [0, 1, 2].map((lv) => ({ level: lv, format: [LevelFormat.DECIMAL, LevelFormat.LOWER_LETTER, LevelFormat.LOWER_ROMAN][lv], text: `%${lv + 1}.`, alignment: AlignmentType.LEFT,
        style: { paragraph: { indent: { left: 420 + lv * 360, hanging: 320 } }, run: { color: C.accentText, bold: true } } })) },
    ],
  },
  sections: [{
    properties: { titlePage: true, page: { margin: { top: 1300, bottom: 1200, left: 1300, right: 1300 } } },
    headers: {
      default: new Header({ children: [new Paragraph({
        border: { bottom: { style: BorderStyle.SINGLE, size: 6, color: C.accent, space: 4 } },
        tabStops: [{ type: TabStopType.RIGHT, position: CONTENT_W }],
        children: [
          new TextRun({ text: 'OnionProcOparetor', font: FONT, size: 16, bold: true, color: C.accentText }),
          new TextRun({ text: `\t${docNo}: ${docName}`, font: FONT, size: 16, color: C.text2 }),
        ] })] }),
      first: new Header({ children: [new Paragraph({ children: [] })] }),
    },
    footers: {
      default: new Footer({ children: [new Paragraph({ alignment: AlignmentType.RIGHT, children: [
        new TextRun({ text: 'หน้า ', font: FONT, size: 16, color: C.text2 }),
        new TextRun({ children: [PageNumber.CURRENT], font: FONT, size: 16, color: C.text2 }),
        new TextRun({ text: ' / ', font: FONT, size: 16, color: C.text2 }),
        new TextRun({ children: [PageNumber.TOTAL_PAGES], font: FONT, size: 16, color: C.text2 }),
      ] })] }),
      first: new Footer({ children: [new Paragraph({ children: [] })] }),
    },
    children: [...cover, ...body],
  }],
});

Packer.toBuffer(doc).then((buf) => { fs.writeFileSync(outPath, buf); console.log('wrote', outPath, 'next diag', diagIdx); });
