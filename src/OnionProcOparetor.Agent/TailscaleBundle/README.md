# TailscaleBundle

ตัวติดตั้ง Agent จะลง Tailscale ให้เครื่องนักเรียนเพื่อใช้เป็นเส้นทางสำรอง แต่ไฟล์ติดตั้งของ Tailscale ไม่ได้แนบไว้ใน repo

1. ดาวน์โหลด **tailscale-setup-1.102.3-amd64.msi** จาก https://pkgs.tailscale.com/stable/#windows
2. วางไว้ในโฟลเดอร์นี้โดยใช้ชื่อไฟล์เดิม (ชื่อไฟล์ถูกอ้างใน `installer/OnionProcOparetor.Agent.wxs`)
3. ตรวจ hash ให้ตรงกับ `tailscale-setup-1.102.3-amd64.msi.sha256`

```powershell
(Get-FileHash .\tailscale-setup-1.102.3-amd64.msi -Algorithm SHA256).Hash
```