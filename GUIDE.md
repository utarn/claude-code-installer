# คู่มือการติดตั้ง Claude Code Auto-Installer

คู่มือนี้สรุปวิธีติดตั้งและใช้งานตัวติดตั้งจาก GitHub repository `utarn/claude-code-installer` แบบบรรทัดเดียว ผ่าน PowerShell บน Windows

## สิ่งที่ต้องมีก่อนติดตั้ง

- Windows 10 หรือ Windows 11 (x64)
- PowerShell 5.1 ขึ้นไป (แนะนำ PowerShell 7)
- สิทธิ์ผู้ดูแลระบบ (Administrator) สำหรับการติดตั้งแบบ machine-wide
- การเชื่อมต่ออินเทอร์เน็ต (ใช้ `winget`, `npm`, `pip` และ GitHub)
- API key ของ Anthropic-compatible endpoint และ (ถ้าใช้ DeepSeek Harness) OpenRouter API key (ถามแบบโต้ตอบระหว่างติดตั้ง หรือส่งผ่าน `--api-key` / `--openrouter-api-key`)
- ตัวเลือก: ติดตั้ง `gh` (GitHub CLI) และรัน `gh auth login` หาก repository เป็นแบบ private

> หมายเหตุ: ขณะนี้ repository `utarn/claude-code-installer` เป็น **private** ดังนั้นคำสั่งที่ดึงจาก GitHub แบบไม่ยืนยันตัวตนจะได้ HTTP 404 ให้ใช้คำสั่งเวอร์ชัน `gh` ด้านล่าง หรือทำให้ repository เป็น public ก่อน

---

## ติดตั้งแบบบรรทัดเดียวจาก GitHub (ออนไลน์)

### 1) ติดตั้ง Claude Code และตั้งค่าทุกอย่าง (`ClaudeCodeInstaller.exe`)

ดึงไฟล์จาก GitHub Release ล่าสุดแล้วรันทันที (ใช้ได้เมื่อ repository เป็น public):

```powershell
irm https://github.com/utarn/claude-code-installer/releases/latest/download/ClaudeCodeInstaller.exe -OutFile "$env:TEMP\ClaudeCodeInstaller.exe"; irm https://github.com/utarn/claude-code-installer/releases/latest/download/ClaudeCodeInstaller.exe.config -OutFile "$env:TEMP\ClaudeCodeInstaller.exe.config"; & "$env:TEMP\ClaudeCodeInstaller.exe"
```

สำหรับ repository แบบ private (ต้องติดตั้ง `gh` และ `gh auth login` แล้ว):

```powershell
$d="$env:TEMP\cci"; New-Item -ItemType Directory -Force $d | Out-Null; gh release download -R utarn/claude-code-installer -p ClaudeCodeInstaller.exe -p ClaudeCodeInstaller.exe.config -D $d --clobber; & "$d\ClaudeCodeInstaller.exe"
```

### 2) ติดตั้งเฉพาะ Windows Developer Toolchain (`install-windows-toolchain.ps1`)

รันสคริปต์ตรงจาก GitHub branch `main` (ใช้ได้เมื่อ repository เป็น public):

```powershell
irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install-windows-toolchain.ps1 | iex
```

สำหรับ repository แบบ private (ต้องติดตั้ง `gh` และ `gh auth login` แล้ว):

```powershell
gh api -H "Accept: application/vnd.github.raw" "repos/utarn/claude-code-installer/contents/install-windows-toolchain.ps1?ref=main" | Invoke-Expression
```

### 3) ทดลองก่อนติดตั้งจริง (Dry Run)

```powershell
$p="$env:TEMP\install-windows-toolchain.ps1"; irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install-windows-toolchain.ps1 -OutFile $p; & $p -DryRun
```

หรือใช้กับ `ClaudeCodeInstaller.exe`:

```powershell
& "$env:TEMP\ClaudeCodeInstaller.exe" --dry-run --unattended
```

### 4) ติดตั้งแบบไม่โต้ตอบพร้อมระบุ API key

```powershell
& "$env:TEMP\ClaudeCodeInstaller.exe" --api-key "<YOUR_API_KEY>" --unattended
```

> หาก PowerShell บล็อกการรันสคริปต์ ให้รัน `Set-ExecutionPolicy -Scope Process Bypass` ในหน้าต่าง PowerShell ปัจจุบันก่อน

---

## ขั้นตอนที่ `ClaudeCodeInstaller.exe` ดำเนินการ

1. **API Key และข้อมูลรับรอง** — หา token จาก `--api-key`, ไฟล์ `.exe.config`, `~/.claude/settings.json` เดิม หรือถามแบบซ่อนข้อความ
2. **เครื่องมือพื้นฐานและ CLI** — Git, PowerShell 7, Windows Terminal, VS Code, Node.js LTS, GitHub CLI, GitLab CLI, Bright Data CLI (`bdata`) และตัวเลือก WSL 2/Ubuntu พร้อมตั้งค่า Windows Terminal และทางลัด `ccc`/`cccc`
3. **Claude Code CLI (`claude`)** — ติดตั้งหรืออัปเดตจากตัวติดตั้งทางการ
4. **`~/.claude/settings.json`, onboarding และกฎผู้ใช้** — merge ค่าต่าง ๆ แบบไม่ทำลายข้อมูลเดิม พร้อมสำรองไฟล์ และสร้างกฎ `context7.md`, `gitlab-mr-waiting.md`, `web-search.md`, `model-routing.md` รวมถึงสกิล `find-docs`
5. **Plugin Marketplaces และปลั๊กอิน** — ลงทะเบียน marketplace, ติดตั้ง/อัปเดตปลั๊กอินที่เปิดใช้ และปิดปลั๊กอินตาม `DisabledPlugins`
6. **DeepSeek Harness (`dsh`) และ OpenRouter** — ติดตั้ง/อัปเดต `@deepseek-ai/dsh` ผ่าน npm, ถาม OpenRouter API key, บันทึกที่ `%USERPROFILE%\.dsh\.credentials.yaml`, ตั้งค่า provider `openrouter` + `agent-default-model` (ค่าเริ่มต้น `deepseek/deepseek-v4.1-flash-1214:floor`) และ language servers ใน `%USERPROFILE%\.dsh\profiles\web\cordis.patch.yml`, mirror skills/rules ของ Claude Code ไปที่ `%USERPROFILE%\.dsh\skills` แล้วพิมพ์ตำแหน่งไฟล์สำหรับแก้ไขด้วยตนเอง จากนั้นเปิดใช้งานด้วย `dsh web`

รายละเอียดคีย์การตั้งค่าและอาร์กิวเมนต์ทั้งหมดดูได้ที่ [README.md](README.md)

---

## สิ่งที่ `install-windows-toolchain.ps1` ติดตั้ง (สรุป)

- **Foundation & language toolchains** — Visual C++ Redistributable, OpenSSH, Python 3.14, uv, Go, Rust + rust-analyzer, TypeScript/tsx, VS 2022 Build Tools, LLVM, CMake, Ninja, MSYS2 (gcc/gdb/make/pkgconf/autoconf/automake/libtool)
- **npm & Python global packages** — ชุดเครื่องมือพัฒนาเว็บ (`playwright`, `pnpm`, `vite`, `esbuild`, `eslint`, `prettier`, ฯลฯ), deployment tools (`wrangler`, `vercel`, `netlify-cli`, `pm2`, `prisma`, `drizzle-kit`, `eas-cli`, ฯลฯ), `@cloudflare/next-on-pages`, `@brightdata/cli` (`bdata`), npm LSP servers (`pyright`, `typescript-language-server`, `@shopify/cli`) และแพ็กเกจ Python ทั้ง core และ document
- **Developer CLI & document tools** — `ripgrep`, `fd`, `bat`, `fzf`, `jq`, `tree`, `shellcheck`, `7-Zip`, **SQLite CLI (`sqlite3`)**, **DB Browser for SQLite**, Poppler, QPDF, mutool, GnuPG, Sysinternals Suite, openssl shim
- **Browser & LSP runtimes** — Google Chrome, Playwright Chromium, clangd, gopls, Lua Language Server และ LSP catalog (`lsp-servers.json`) 7 เซิร์ฟเวอร์ (clangd, gopls, lua, pyright, rust-analyzer, typescript, shopify)
- **PostgreSQL & pgAdmin** — PostgreSQL 19.0 (สร้าง role/database `holyclauder`, `.env`, env vars, `libpq.pc`) และ pgAdmin 4 (ตั้งค่า `servers.json`/`pgpass.conf`)
- **Nerd Font & Oh My Posh** — Cascadia Code Nerd Font, Oh My Posh และธีม `M365Princess`

> หมายเหตุ: ไม่มีการติดตั้ง Swift, Kotlin, Ruby, PHP หรือ Java/JDT.LS ในเวอร์ชันปัจจุบัน

---

## ตำแหน่งไฟล์ที่เกี่ยวข้อง

| รายการ | ตำแหน่ง |
| --- | --- |
| Root ของ toolchain | `C:\holyclauder` (เปลี่ยนได้ด้วยพารามิเตอร์ `-Root`) |
| สถานะคอมโพเนนต์ที่ติดตั้ง | `C:\holyclauder\install-state.json` |
| LSP catalog | `C:\holyclauder\share\lsp-servers.json` |
| ไฟล์ตั้งค่า Claude | `%USERPROFILE%\.claude\settings.json` |
| กฎผู้ใช้ | `%USERPROFILE%\.claude\rules\` |
| สกิลค้นหาเอกสาร | `%USERPROFILE%\.claude\skills\find-docs\SKILL.md` |
| สำเนาสำรอง | `%USERPROFILE%\.claude\backups\` |
| DeepSeek Harness home (`DSH_HOME`) | `%USERPROFILE%\.dsh` |
| ไฟล์ตั้งค่า DeepSeek Harness (`web` profile) | `%USERPROFILE%\.dsh\profiles\web\cordis.patch.yml` |
| OpenRouter API key ของ DeepSeek Harness | `%USERPROFILE%\.dsh\.credentials.yaml` (`refs.OPENROUTER_API_KEY`) |
| Skills ของ DeepSeek Harness (mirror จาก Claude Code) | `%USERPROFILE%\.dsh\skills\` |

---

## ตัวอย่างคำสั่งที่ใช้บ่อย

```powershell
# อัปเดต Claude Code, marketplace, ปลั๊กอิน และการตั้งค่าผู้ใช้เท่านั้น
.\ClaudeCodeInstaller.exe --update-only

# ถอนการติดตั้งเฉพาะคอมโพเนนต์ที่ตัวติดตั้งนี้บันทึกไว้
.\ClaudeCodeInstaller.exe --uninstall

# ติดตั้ง/ตั้งค่าเฉพาะ Nerd Font, Oh My Posh และโปรไฟล์
.\ClaudeCodeInstaller.exe --only-shell-customization

# ติดตั้งเฉพาะเครื่องมือ extended ที่ตรงกับชื่อที่ระบุ
.\ClaudeCodeInstaller.exe --only-extended sqlite

# รันสคริปต์ toolchain พร้อมกำหนด root และไม่แตะการตั้งค่า Claude
.\install-windows-toolchain.ps1 -Root "C:\holyclauder" -SkipSettings

# เปิดใช้ WSL 2 + Ubuntu WSL ระหว่างติดตั้ง
.\ClaudeCodeInstaller.exe --install-wsl --wsl-distro Ubuntu

# ติดตั้ง/ตั้งค่าเฉพาะ DeepSeek Harness (dsh) และ OpenRouter
.\ClaudeCodeInstaller.exe --only-deepseek-harness --openrouter-api-key "sk-or-..."
```

---

## การแก้ปัญหาเบื้องต้น

| อาการ | แนวทางแก้ไข |
| --- | --- |
| คำสั่งดาวน์โหลดจาก GitHub ได้ 404 | repository เป็น private ให้ใช้คำสั่งเวอร์ชัน `gh` ด้านบน หลัง `gh auth login` หรือเปลี่ยน repository เป็น public |
| PowerShell ไม่ยอมรันสคริปต์ | รัน `Set-ExecutionPolicy -Scope Process Bypass` ก่อน |
| `winget` ไม่มีหรือติดตั้งไม่สำเร็จ | ตัวติดตั้ง `ClaudeCodeInstaller.exe` จะ fallback ไปดาวน์โหลดตัวติดตั้งผ่าน HTTPS โดยตรงให้อัตโนมัติ |
| ไม่มี `npm` ทำให้ติดตั้ง `bdata` ไม่ได้ | ติดตั้ง Node.js LTS ก่อน (หรือให้ตัวติดตั้งติดตั้งให้ในขั้นตอนที่ 2) แล้วรันซ้ำ |
| DeepSeek Harness แจ้งว่า Node.js เวอร์ชันไม่รองรับ | ต้องใช้ Node.js `^24.22.3` หรือ `>=26.13.1` — อัปเกรด Node.js LTS หรือให้ตัวติดตั้งอัปเกรดผ่าน winget แล้วรันซ้ำ |
| ต้องการแก้ไข OpenRouter provider/models ของ DeepSeek Harness ด้วยตนเอง | แก้ `%USERPROFILE%\.dsh\profiles\web\cordis.patch.yml` (บล็อก `openrouter-provider`) และคีย์ใน `%USERPROFILE%\.dsh\.credentials.yaml` (`refs.OPENROUTER_API_KEY`) |
| ต้องการดูว่าจะทำอะไรบ้างก่อน | ใช้ `--dry-run` กับ `ClaudeCodeInstaller.exe` หรือ `-DryRun` กับ `install-windows-toolchain.ps1` |

---

## การ build และลงลายเซ็น

การ build และลงลายเซ็น Authenticode (`build-and-sign.ps1`) มีรายละเอียดอยู่ในหัวข้อ "การ build และการลงลายเซ็น Authenticode" ของ [README.md](README.md)
