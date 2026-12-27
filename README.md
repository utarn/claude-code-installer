# Claude Code Auto-Installer

โปรแกรมช่วยติดตั้งและตั้งค่าสภาพแวดล้อมการเขียนโค้ดบน Windows ให้เสร็จในครั้งเดียว ครอบคลุม **Claude Code**, **DeepSeek Harness (`dsh`)** และเครื่องมือสำหรับนักพัฒนาที่จำเป็น ไม่ต้องติดตั้งทีละตัวเอง

---

## ติดตั้งแบบง่าย (คัดลอกไปวางใน PowerShell แล้วกด Enter)

```powershell
irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install.ps1 | iex
```

สคริปต์นี้จะดาวน์โหลดตัวติดตั้งเวอร์ชันล่าสุดจาก GitHub Release ตรวจสอบไฟล์ด้วย SHA-256 แล้วเริ่มการติดตั้งให้อัตโนมัติ โดยระหว่างติดตั้งโปรแกรมจะถามรหัส API ที่จำเป็นแบบซ่อนข้อความบนหน้าจอ

> ต้องใช้อินเทอร์เน็ตและบัญชีผู้ใช้ Windows ปกติ (บางขั้นตอนอาจขอสิทธิ์ผู้ดูแลระบบ)
> หาก PowerShell แจ้งว่าไม่สามารถรันสคริปต์ได้ ให้รัน `Set-ExecutionPolicy -Scope Process Bypass` ในหน้าต่าง PowerShell ปัจจุบันก่อน

### ระบุตัวเลือกเพิ่มเติมผ่านคำสั่งเดียว

```powershell
# ดูตัวอย่างว่าจะทำอะไรบ้าง โดยยังไม่แก้ไขอะไรในเครื่อง
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install.ps1))) --dry-run --unattended

# ติดตั้งแบบไม่ต้องตอบคำถาม พร้อมระบุ API key
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install.ps1))) --api-key "<YOUR_API_KEY>" --unattended
```

หรือดาวน์โหลดสคริปต์เก็บไว้แล้วรันซ้ำได้:

```powershell
irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install.ps1 -OutFile .\install.ps1
.\install.ps1 --dry-run --unattended
```

---

## สิ่งที่จะได้รับหลังติดตั้ง

- **เครื่องมือพื้นฐานสำหรับนักพัฒนา** — Git, PowerShell 7, Windows Terminal, Visual Studio Code, Node.js LTS, GitHub CLI (`gh`), GitLab CLI (`glab`), Bright Data CLI (`bdata`) และ WSL 2 / Ubuntu (เปิดใช้เมื่อเลือก)
- **Windows Terminal พร้อมใช้งานทันที** — ตั้ง PowerShell 7 เป็นเชลล์เริ่มต้น ฟอนต์ Cascadia Code Nerd Font และธีม Oh My Posh `M365Princess`
- **Claude Code CLI (`claude`)** — ติดตั้งหรืออัปเดตเวอร์ชันล่าสุด พร้อมตั้งค่าหน้าจอ ภาษา โมเดล และกฎการใช้งานให้
- **ปลั๊กอินและสกิลยอดนิยม** — ลงทะเบียน marketplace และติดตั้งปลั๊กอิน/สกิลที่กำหนดไว้ให้อัตโนมัติ
- **DeepSeek Harness (`dsh`)** — ติดตั้ง ตั้งค่า OpenRouter และซิงก์สกิล/กฎจาก Claude Code ให้
- **ทางลัดพร้อมใช้ในเทอร์มินัล**
  - `claude` — เริ่มใช้งาน Claude Code
  - `ccc` — รัน `claude --dangerously-skip-permissions`
  - `cccc` — รันต่อจากเซสชันล่าสุด
  - `dsh web` — เปิดหน้าเว็บของ DeepSeek Harness
- **เครื่องมือสำหรับนักพัฒนาเพิ่มเติม** — Python, Go, Rust, ชุดเครื่องมือ C/C++, PostgreSQL, pgAdmin, เครื่องมือ CLI และ LSP ต่าง ๆ

การรันซ้ำจะข้ามสิ่งที่ติดตั้งไว้แล้วและอัปเดตเฉพาะส่วนที่จำเป็น จึงรันซ้ำได้อย่างปลอดภัย

---

## หลังติดตั้งเสร็จ

1. เปิด **Windows Terminal** หน้าต่างใหม่ (จะได้ PowerShell 7 เป็นค่าเริ่มต้น)
2. พิมพ์ `claude` เพื่อเริ่มใช้งาน Claude Code
3. หากใช้ DeepSeek Harness ให้พิมพ์ `dsh web`
4. หากต้องใช้ `gh`, `glab` หรือ `bdata` ให้เข้าสู่ระบบตามคำแนะนำ (`gh auth login`, `glab auth login`, `bdata login`)

---

## ตัวเลือกที่ใช้บ่อย

| ต้องการทำอะไร | คำสั่ง (ต่อท้าย `.\install.ps1` หรือคำสั่งแบบ scriptblock ด้านบน) |
| --- | --- |
| ดูแผนก่อนติดตั้งจริง | `--dry-run --unattended` |
| ติดตั้งแบบไม่ถามอะไร | `--unattended` |
| อัปเดต Claude Code, ปลั๊กอิน และการตั้งค่าเท่านั้น | `--update-only` |
| ตั้งค่าเฉพาะ DeepSeek Harness | `--only-deepseek-harness` |
| ตั้งค่าเฉพาะธีมเทอร์มินัลและโปรไฟล์ | `--only-shell-customization` |
| ติดตั้ง WSL 2 + Ubuntu | `--install-wsl` |
| ถอนการติดตั้งสิ่งที่ตัวติดตั้งนี้ติดตั้งไว้ | `--uninstall` |

---

## เอกสารเพิ่มเติม

- [detail.md](detail.md) — รายละเอียดทางเทคนิคทั้งหมด: คีย์ตั้งค่าใน `ClaudeCodeInstaller.exe.config`, อาร์กิวเมนต์บรรทัดคำสั่งทุกตัว, ขั้นตอนการทำงานอย่างละเอียด และวิธี build/ลงลายเซ็น
- [GUIDE.md](GUIDE.md) — คู่มือการติดตั้งและใช้งานแบบเป็นขั้นตอน
