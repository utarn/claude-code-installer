# รายละเอียดทางเทคนิค — Claude Code Auto-Installer (`ClaudeCodeInstaller.exe`)

ตัวติดตั้งและตั้งค่าระบบแบบไฟล์เดียว (self-contained) สำหรับ Windows x64 สำหรับ **Claude Code**, **DeepSeek Harness (`dsh`)** และชุดเครื่องมือสำหรับนักพัฒนาครบชุด สร้างด้วย .NET 10 (`net10.0-windows`)

> สำหรับภาพรวมและวิธีใช้งานเบื้องต้น ดูที่ [README.md](README.md) และคู่มือแบบเป็นขั้นตอนดูที่ [GUIDE.md](GUIDE.md)

---

## สิ่งที่ `ClaudeCodeInstaller.exe` ติดตั้งและตั้งค่า

การรัน `ClaudeCodeInstaller.exe` จะทำงานเป็นลำดับ 6 ขั้นตอนแบบ idempotent (รันซ้ำได้โดยไม่เกิดผลซ้ำ):

1. **API Key และข้อมูลรับรอง**
   - หา `ANTHROPIC_AUTH_TOKEN` จาก `--api-key`, ไฟล์ `<executable>.exe.config` (`AnthropicAuthToken`), ไฟล์ `~/.claude/settings.json` ที่มีอยู่เดิม, หรือถามแบบซ่อนข้อความบนคอนโซล (จะข้ามอัตโนมัติเมื่อกำหนด `--unattended`)
2. **ข้อกำหนดเบื้องต้นสำหรับนักพัฒนาบน Windows, CLI, WSL (ตัวเลือก) และโปรไฟล์เทอร์มินัล**
   - ติดตั้ง (หรืออัปเกรดเมื่อใช้โหมด `--update-only`) **Git for Windows** (`Git.Git`), **PowerShell 7** (`Microsoft.PowerShell`), **Windows Terminal** (`Microsoft.WindowsTerminal`), **Visual Studio Code** (`Microsoft.VisualStudioCode`), **Node.js LTS** (`OpenJS.NodeJS.LTS`), **GitHub CLI** (`gh` / `GitHub.cli`) และ **GitLab CLI** (`glab` / `GLab.GLab`) ผ่าน `winget` พร้อม fallback อัตโนมัติไปยังตัวติดตั้งแบบเงียบผ่าน HTTPS หรือไฟล์ archive โดยตรงหาก `winget` ใช้งานไม่ได้
   - ติดตั้ง (หรืออัปเกรด) **Bright Data CLI** (`bdata`) แบบ global ผ่าน `npm install -g @brightdata/cli`
   - รองรับการติดตั้ง **WSL 2** และ **Ubuntu WSL** แบบเลือกเปิดใช้ (`--install-wsl` / `--wsl-distro <name>` หรือ `InstallWsl=true` ใน `.exe.config`)
   - ตั้งค่า **Windows Terminal** (`settings.json` ทั้งรุ่น Microsoft Store/MSIX และรุ่น unpackaged) ให้ PowerShell 7 เป็น `defaultProfile`
   - เพิ่มฟังก์ชันลัด `ccc` และ `cccc` แบบไม่ทำลายข้อมูลเดิมลงใน `Documents\PowerShell\Microsoft.PowerShell_profile.ps1`:
     - `ccc` → `claude --dangerously-skip-permissions @args`
     - `cccc` → `claude --dangerously-skip-permissions --continue @args`
3. **Claude Code Native CLI (`claude`)**
   - ติดตั้ง Claude Code ผ่านตัวติดตั้ง PowerShell ทางการ (`https://claude.ai/install.ps1`, พร้อม fallback เป็น `https://claude.ai/install.cmd` และ `winget` `Anthropic.ClaudeCode`) หรืออัปเดตการติดตั้งเดิม (`claude update`)
   - ตรวจสอบให้ `%USERPROFILE%\.local\bin` ถูกเพิ่มไว้ในทั้ง persistent User `PATH` และ `PATH` ของโปรเซสปัจจุบัน
4. **`~/.claude/settings.json`, onboarding ของ `~/.claude.json` และกฎผู้ใช้**
   - สร้างสำเนาสำรองของ `~/.claude/settings.json` เดิมพร้อม timestamp ไว้ที่ `~/.claude/backups/settings.json.<yyyyMMdd-HHmmss>.bak` ก่อนทำการ merge
   - merge แบบไม่ทำลายข้อมูลเดิมของ endpoint URL, auth token, timeout, การกำหนดเส้นทางโมเดล Opus/Sonnet/Haiku/Subagent, การตั้งค่า thinking/effort, สวิตช์เปิด/ปิดฟีเจอร์, `permissions.deny` (โดยคงกฎ `permissions.allow` เดิมไว้), `modelSettings`, `extraKnownMarketplaces` และ `enabledPlugins` ลงใน `~/.claude/settings.json`
   - ระบุว่า onboarding เสร็จสิ้นใน `~/.claude.json` (`"hasCompletedOnboarding": true`, `"installMethod": "native"`)
   - สร้างกฎระดับผู้ใช้และสกิลค้นหาเอกสารไว้ใต้ `~/.claude/` (สร้างสำเนาสำรองพร้อม timestamp ใต้ `~/.claude/backups/` หากไฟล์เดิมมีเนื้อหาต่างกัน):
     - `~/.claude/rules/context7.md` (กฎการค้นหาเอกสารไลบรารีแบบสดผ่าน Context7)
     - `~/.claude/rules/gitlab-mr-waiting.md` (กฎการ polling สถานะ GitLab MR/pipeline แบบเชิงรุก)
     - `~/.claude/rules/web-search.md` (กฎการค้นหาเว็บผ่าน CLI `bdata`)
     - `~/.claude/rules/model-routing.md` (Opus สงวนไว้สำหรับงานออกแบบ/กราฟิก; Sonnet สำหรับอย่างอื่นทั้งหมด รวมถึงการเขียนโค้ด)
     - `~/.claude/skills/find-docs/SKILL.md` (สกิล `find-docs` ที่ขับเคลื่อนด้วย `npx ctx7@latest`)
5. **Plugin Marketplaces, `utarn-skills@utarn` และปลั๊กอิน Claude Code ทางการ**
   - ลงทะเบียน GitHub marketplace ที่กำหนดไว้ (`utarn/engineer-skills`, `handgemacht-ai/done`), รัน `claude plugin marketplace update`, ติดตั้งหรืออัปเดต `utarn-skills@utarn` ก่อน ตามด้วยปลั๊กอินทางการและจากบุคคลที่สามทั้งหมดที่กำหนดไว้ (รวมถึง `brightdata-plugin@claude-plugins-official`) ใน scope `user` และปิดปลั๊กอินที่ไม่ต้องการตามรายการใน `DisabledPlugins`
6. **DeepSeek Harness (`dsh`), OpenRouter API Key, Skills และ Language Servers**
   - ตรวจสอบ Node.js ตามข้อกำหนดของ `@deepseek-ai/dsh` (`^24.22.3 || >=26.13.1`) และติดตั้ง/อัปเดต CLI `dsh` แบบ global ผ่าน `npm install -g @deepseek-ai/dsh@latest`
   - **ถาม OpenRouter API key แบบซ่อนข้อความบนคอนโซล** (หรือใช้ `--openrouter-api-key`, `OpenRouterApiKey` ใน `.exe.config`, หรือใช้ key เดิมที่มีอยู่แล้ว) จากนั้นบันทึกเป็น `refs.OPENROUTER_API_KEY` ใน `%USERPROFILE%\.dsh\.credentials.yaml`
   - เขียน/merge โปรไฟล์ `%USERPROFILE%\.dsh\profiles\web\cordis.patch.yml` แบบไม่ทำลายข้อมูลเดิม (สำรองไฟล์เดิมไว้ใน `%USERPROFILE%\.dsh\backups\`):
     - เพิ่ม provider `openrouter` (`@deepseek-ai/dsh-llm-pi-ai/provider`) ที่ใช้ `apiKeyEnv: OPENROUTER_API_KEY`, `baseURL` (ค่าเริ่มต้น `https://openrouter.ai/api/v1`) และโมเดลจากคอนฟิก (ค่าเริ่มต้น `deepseek/deepseek-v4.1-flash-1214:floor`)
     - ตั้ง `agent-default-model` เป็น `openrouter` / `deepseek/deepseek-v4.1-flash-1214:floor`
     - ตรวจหา language server ที่ติดตั้งอยู่ (`typescript-language-server`, `pyright-langserver`, `clangd`, `rust-analyzer`, `csharp-ls`, `gopls`, `lua-language-server`), ติดตั้งแพ็กเกจ `@deepseek-ai/dsh-lsp`, `@deepseek-ai/dsh-lsp-stdio`, `@deepseek-ai/dsh-tool-lsp` เวอร์ชันเดียวกับ `dsh` ผ่าน `dsh plugin --profile web add ...` และเพิ่มรายการ `lsp` / `lsp-stdio` / `tool-lsp` (บล็อก managed จะอัปเดตเมื่อรันซ้ำ)
   - mirror **skills และ rules ของ Claude Code** (`~/.claude/skills`, skills ใต้ `~/.claude/plugins`, และ `~/.claude/rules/*.md`) ไปที่ `%USERPROFILE%\.dsh\skills` (รูปแบบ `SKILL.md` / `<name>.md` ที่มี YAML frontmatter `name` และ `description`) โดยไม่เขียนทับ skill ที่ผู้ใช้มีอยู่เดิม และบันทึกรายการที่สร้างไว้ใน `%USERPROFILE%\.dsh\claude-code-installer-sync.json`
   - แสดงเส้นทางไฟล์ให้แก้ไขด้วยตนเองท้ายขั้นตอน: `%USERPROFILE%\.dsh\profiles\web\cordis.patch.yml` (แก้ `providers.openrouter` / `models`), `%USERPROFILE%\.dsh\.credentials.yaml` (แก้ `refs.OPENROUTER_API_KEY`) และเปิดใช้งานด้วย `dsh web`
   - `--uninstall` จะลบเฉพาะ skill ที่ตัวติดตั้ง mirror ไว้, บล็อก LSP ที่ managed และแพ็กเกจ `dsh` ที่ตัวติดตั้งเป็นผู้ติดตั้ง (ไม่ลบ provider/credentials ของผู้ใช้)

---

## การแจกจ่ายและลำดับความสำคัญของการตั้งค่า

### การแจกจ่ายตัวติดตั้ง

แจกจ่ายไฟล์ที่ publish แล้วทั้งสองไฟล์ใน `dist\` ไว้ในโฟลเดอร์เดียวกัน:

```text
ClaudeCodeInstaller.exe
ClaudeCodeInstaller.exe.config
```

### สคริปต์ติดตั้งแบบ one-liner (`install.ps1`)

ไฟล์ `install.ps1` ที่ราก repository ใช้สำหรับติดตั้งจาก GitHub แบบบรรทัดเดียว:

```powershell
irm https://raw.githubusercontent.com/utarn/claude-code-installer/main/install.ps1 | iex
```

สคริปต์จะดาวน์โหลดไฟล์ล่าสุดจาก `https://github.com/utarn/claude-code-installer/releases/latest/download/` ได้แก่ `ClaudeCodeInstaller.exe`, `ClaudeCodeInstaller.exe.config` และ `SHA256SUMS.txt` ตรวจสอบ SHA-256 ของทั้งสองไฟล์ก่อนรัน และส่งอาร์กิวเมนต์ที่เหลือต่อให้ `ClaudeCodeInstaller.exe` ทุกตัว (เช่น `--dry-run --unattended`) จากนั้นลบโฟลเดอร์ชั่วคราวเมื่อทำงานเสร็จ

### ลำดับความสำคัญของการตั้งค่าและพฤติกรรม fallback

การตั้งค่าจะถูกแก้ไขตามลำดับความสำคัญจากสูงไปต่ำดังนี้:

1. **อาร์กิวเมนต์บรรทัดคำสั่ง** (เช่น `--api-key`, `--base-url`, `--opus-model`, `--config <path>`)
2. **ไฟล์ config XML ประกอบ** (`<executable>.exe.config`)
3. **ค่าเริ่มต้นที่ compile ไว้ในตัว** (`DefaultValues`)

หลักประกันของ fallback:

- **`.exe.config` หายไปหรือไม่ครบถ้วน**: หากไม่มีไฟล์ `ClaudeCodeInstaller.exe.config`, ถูกลบ, หรือไฟล์เสียหาย—หรือมีรายการ `<add key="..." />` บางรายการถูกเอาออกหรือเว้นค่าว่าง—ตัวติดตั้งจะบันทึกข้อความแจ้งเตือนแบบไม่ร้ายแรงและ fallback ไปใช้ค่าเริ่มต้นที่ compile ไว้ได้อย่างเรียบร้อย (`AnthropicAuthToken` ตั้งค่าเริ่มต้นเป็น `""` โดยเจตนา เพื่อให้ถามผู้ใช้แบบโต้ตอบ เว้นแต่จะกำหนดทับ)
- **เปลี่ยนชื่อไฟล์ executable**: การค้นหา config จะแก้ไขชื่อ `<ProcessPath>.config` แบบไดนามิก หากคุณเปลี่ยนชื่อ `ClaudeCodeInstaller.exe` เป็น `TeamClaudeSetup.exe` ให้เปลี่ยนชื่อไฟล์ประกอบเป็น `TeamClaudeSetup.exe.config` ด้วย (หรือรัน `TeamClaudeSetup.exe --generate-config` เพื่อสร้างไฟล์ config เริ่มต้นที่สะอาดและตรงกับชื่อ executable ใหม่)

---

## เอกสารอ้างอิง `<executable>.exe.config`

คีย์ทั้งหมดอยู่ภายใต้ `<configuration><appSettings>` ใน `ClaudeCodeInstaller.exe.config`:

### 1. API Endpoint และการยืนยันตัวตน

| คีย์ | ชนิด | ค่าเริ่มต้น | คำอธิบาย |
| --- | --- | --- | --- |
| `AnthropicBaseUrl` | `string` | `https://openrouter.ai/api` | Base URL ที่เขียนลง `env.ANTHROPIC_BASE_URL` ใน `~/.claude/settings.json` |
| `AnthropicAuthToken` | `string` | `""` | API auth token (`env.ANTHROPIC_AUTH_TOKEN`) เว้นว่าง `""` เพื่อถามแบบโต้ตอบหรือใช้ token เดิมที่มีอยู่ |
| `ApiTimeoutMs` | `int` | `3000000` | เวลาหมดอายุของคำขอเป็นมิลลิวินาที (`env.API_TIMEOUT_MS`, `3000000` = 50 นาที) |
| `OpenRouterBaseUrl` | `string` | `https://openrouter.ai/api/v1` | Base URL ของ provider `openrouter` ที่เขียนลง `cordis.patch.yml` ของ DeepSeek Harness |
| `OpenRouterApiKey` | `string` | `""` | API key ของ OpenRouter สำหรับ DeepSeek Harness (เว้นว่างเพื่อถามแบบโต้ตอบ; บันทึกลง `.credentials.yaml` เป็น `refs.OPENROUTER_API_KEY`) |

### 2. การกำหนดเส้นทางโมเดลและการตั้งค่าหน้าต่าง context

| คีย์ | ชนิด | ค่าเริ่มต้น | คำอธิบาย |
| --- | --- | --- | --- |
| `DefaultOpusModel` | `string` | `thinkingmachines/inkling-2-small:floor` | โมเดลที่แมปกับ `env.ANTHROPIC_DEFAULT_OPUS_MODEL` |
| `DefaultSonnetModel` | `string` | `deepseek/deepseek-v4.1-flash-1214:floor` | โมเดลที่แมปกับ `env.ANTHROPIC_DEFAULT_SONNET_MODEL` |
| `DefaultHaikuModel` | `string` | `deepseek/deepseek-v4.1-flash-1214:floor` | โมเดลที่แมปกับ `env.ANTHROPIC_DEFAULT_HAIKU_MODEL` |
| `SubagentModel` | `string` | `deepseek/deepseek-v4.1-flash-1214:floor` | โมเดลที่แมปกับ `env.CLAUDE_CODE_SUBAGENT_MODEL` |
| `DisableUnknownModelWindowEnforcement` | `bool` | `true` | กำหนด `env.CLAUDE_CODE_DISABLE_UNKNOWN_MODEL_WINDOW_ENFORCEMENT` (`"true"`/`"false"`) |

### 3. การตั้งค่า Claude Code (`~/.claude/settings.json` และ `~/.claude.json`)

| คีย์ | ชนิด | ค่าเริ่มต้น | คำอธิบาย |
| --- | --- | --- | --- |
| `PrimaryModel` | `string` | `opus` | ระดับหรือ ID ของโมเดลหลักที่ใช้งาน (`model`) |
| `EffortLevel` | `string` | `xhigh` | ระดับ reasoning effort เริ่มต้น (`low`, `medium`, `high`, `xhigh`) |
| `AlwaysThinkingEnabled` | `bool` | `true` | เปิดใช้ extended thinking เป็นค่าเริ่มต้น (`alwaysThinkingEnabled`) |
| `DisableClaudeAiConnectors` | `bool` | `true` | กำหนด `disableClaudeAiConnectors` |
| `DisableBundledSkills` | `bool` | `true` | กำหนด `disableBundledSkills` |
| `DisableRemoteControl` | `bool` | `true` | กำหนด `disableRemoteControl` |
| `DisableWorkflows` | `bool` | `true` | กำหนด `disableWorkflows` |
| `DisableArtifact` | `bool` | `true` | กำหนด `disableArtifact` |
| `AutoUpdatesChannel` | `string` | `latest` | ช่องอัปเดต release (`latest` หรือ `stable`) |
| `TuiMode` | `string` | `default` | โหมด TUI ของเทอร์มินัล (`tui`) |
| `SkipDangerousModePermissionPrompt` | `bool` | `true` | ข้ามคำถามยืนยันเมื่อเปิดด้วย `--dangerously-skip-permissions` |
| `Theme` | `string` | `dark` | ธีมสีของ Claude Code (`theme`) |
| `AutoCompactEnabled` | `bool` | `true` | เปิดใช้การ compact context อัตโนมัติ (`autoCompactEnabled`) |
| `DeniedPermissions` | `csv` | `EnterPlanMode,ExitPlanMode,DesignSync,NotebookEdit,SendMessage,PushNotification,RemoteTrigger,ReportFindings,ScheduleWakeup,AskUserQuestion,CronCreate,CronDelete,CronList` | ชื่อเครื่องมือคั่นด้วยจุลภาคที่เขียนลง `permissions.deny` |
| `ModelSettingsJson` | `json` | `{"deepseek/deepseek-v4.1-flash-1214:floor":{"effortLevel":"medium"},"glm-latest":{"effortLevel":"high"},"gemini-3.7-flash":{"effortLevel":"high"}}` | อ็อบเจกต์ JSON ที่ deep-merge ลง `modelSettings` |

### 4. Plugin Marketplaces และปลั๊กอิน

| คีย์ | ชนิด | ค่าเริ่มต้น | คำอธิบาย |
| --- | --- | --- | --- |
| `Marketplaces` | `semicolon list` | `utarn=utarn/engineer-skills;done=handgemacht-ai/done` | GitHub plugin marketplace รูปแบบ `name=owner/repo` คั่นด้วยอัฒภาค |
| `EnabledPlugins` | `csv` | `utarn-skills@utarn,done@done,pyright-lsp@claude-plugins-official,clangd-lsp@claude-plugins-official,rust-analyzer-lsp@claude-plugins-official,frontend-design@claude-plugins-official,superpowers@claude-plugins-official,playwright@claude-plugins-official,typescript-lsp@claude-plugins-official,code-review@claude-plugins-official,github@claude-plugins-official,csharp-lsp@claude-plugins-official,brightdata-plugin@claude-plugins-official` | ID ปลั๊กอินรูปแบบ `plugin@marketplace` คั่นด้วยจุลภาค ที่จะติดตั้ง/อัปเดตและเปิดใช้ใน scope `user` (`utarn-skills@utarn` จะทำงานก่อน) |
| `DisabledPlugins` | `csv` | `gopls-lsp@claude-plugins-official,lua-lsp@claude-plugins-official,liquid-lsp@claude-plugins-official,skill-creator@claude-plugins-official,claude-md-management@claude-plugins-official,code-simplifier@claude-plugins-official,feature-dev@claude-plugins-official,security-guidance@claude-plugins-official` | ID ปลั๊กอินรูปแบบ `plugin@marketplace` คั่นด้วยจุลภาค ที่จะทำเครื่องหมาย `false` ใน `enabledPlugins` และปิดหากขณะนี้เปิดใช้อยู่ใน scope `user` |

### 5. สวิตช์เปิด/ปิดขั้นตอนการติดตั้งและการตั้งค่า

| คีย์ | ชนิด | ค่าเริ่มต้น | คำอธิบาย |
| --- | --- | --- | --- |
| `InstallGit` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด Git for Windows |
| `InstallPowerShell7` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด PowerShell 7 (`pwsh`) |
| `InstallWindowsTerminal` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด Windows Terminal (`wt`) |
| `InstallVSCode` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด Visual Studio Code (`code`) |
| `InstallNodeJs` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด Node.js LTS (`node` / `npm`) |
| `InstallGitHubCli` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด GitHub CLI (`gh`) |
| `InstallGitLabCli` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด GitLab CLI (`glab`) |
| `InstallBrightDataCli` | `bool` | `true` | ตรวจสอบและติดตั้ง/อัปเกรด Bright Data CLI (`bdata`) แบบ global ผ่าน `npm` |
| `BrightDataCliPackage` | `string` | `@brightdata/cli` | แพ็กเกจ npm ที่ติดตั้งแบบ global สำหรับ CLI `bdata` |
| `InstallWsl` | `bool` | `false` | เปิดใช้การตรวจสอบ/ติดตั้ง WSL 2 แบบเลือกเปิด (เปิดได้ผ่าน `--install-wsl` ด้วย) |
| `InstallUbuntuWsl` | `bool` | `true` | เมื่อ `InstallWsl=true` จะติดตั้ง/ตรวจสอบดิสโทร Ubuntu WSL ที่กำหนด (`--no-launch`) |
| `WslDistroName` | `string` | `Ubuntu` | ชื่อดิสโทร WSL ที่ส่งให้ `wsl --install -d <name> --no-launch` |
| `InstallClaudeCode` | `bool` | `true` | ติดตั้งหรืออัปเดต Claude Code CLI แบบ native (`claude`) |
| `InstallExtendedToolchain` | `bool` | `true` | ตรวจสอบและติดตั้ง extended toolchain จาก provisioning block ทั้งสี่ส่วน (Python/uv, Go, Rust, toolchain C/C++, แพ็กเกจ npm/Python, เครื่องมือ CLI/เอกสาร, Chrome/Playwright, LSP runtime, PostgreSQL, pgAdmin) คอมโพเนนต์ใดก็ตามที่มีอยู่แล้วจะถูกข้าม ไม่ว่าจะเป็นเวอร์ชันใด ส่วนที่ขาดจะได้ release stable ล่าสุด |
| `InstallDeepSeekHarness` | `bool` | `true` | ติดตั้ง/อัปเดต DeepSeek Harness (`dsh`), ตั้งค่า OpenRouter provider/credentials, mirror Claude skills/rules และตั้งค่า LSP servers |
| `DeepSeekHarnessPackage` | `string` | `@deepseek-ai/dsh` | แพ็กเกจ npm ที่ติดตั้งแบบ global สำหรับ CLI `dsh` |
| `DeepSeekHarnessProfile` | `string` | `web` | ชื่อ profile ใต้ `$DSH_HOME/profiles/<name>` ที่เขียน `cordis.patch.yml` |
| `InstallAntigravityCli` | `bool` | `true` | ติดตั้ง Google Antigravity CLI (`agy`) หากยังไม่มี, mirror สกิล/กฎ Claude Code ระดับ global ไปที่ `~/.gemini/config/` และรัน `agy plugin import claude --force` เพื่อนำเข้าปลั๊กอิน Claude Code ที่เปิดใช้อยู่ |
| `InstallShellCustomization` | `bool` | `true` | ติดตั้ง Cascadia Code Nerd Font (CaskaydiaCove NF), ติดตั้ง Oh My Posh, ดาวน์โหลดธีม `M365Princess`, ตั้งค่าโปรไฟล์ทั้ง PowerShell 5.1 และ PowerShell 7 และตั้ง Nerd Font เป็นฟอนต์เริ่มต้นของ Windows Terminal สำหรับทั้งสองโปรไฟล์ |
| `InstallAndUpdatePlugins` | `bool` | `true` | ลงทะเบียน/รีเฟรช plugin marketplace และติดตั้ง/อัปเดต/ปิดปลั๊กอินตามที่กำหนด |
| `InstallUserRules` | `bool` | `true` | สร้างกฎผู้ใช้ (`context7.md`, `gitlab-mr-waiting.md`, `web-search.md`, `model-routing.md`) และ `find-docs/SKILL.md` |
| `ConfigureTerminalAndPwshProfile` | `bool` | `true` | ตั้ง `defaultProfile` ของ Windows Terminal เป็น PowerShell 7 (สร้าง `settings.json` เริ่มต้นให้อัตโนมัติเมื่อ Windows Terminal ติดตั้งแล้วแต่ยังไม่มีไฟล์ และใช้ GUID ของ PowerShell 7 แม้ในไฟล์จะไม่มีรายการโปรไฟล์ PowerShell 7) และเพิ่มทางลัด `ccc`/`cccc` |

### 6. URL ดาวน์โหลดของตัวติดตั้ง

| คีย์ | ชนิด | ค่าเริ่มต้น | คำอธิบาย |
| --- | --- | --- | --- |
| `ClaudeInstallScriptUrl` | `string` | `https://claude.ai/install.ps1` | URL ของสคริปต์ติดตั้ง PowerShell สำหรับการติดตั้ง Claude Code CLI ครั้งใหม่ |
| `VSCodeDownloadUrl` | `string` | `https://update.code.visualstudio.com/latest/win32-x64-user/stable` | URL fallback ผ่าน HTTPS โดยตรงสำหรับตัวติดตั้ง VS Code รุ่น user |

---

## อาร์กิวเมนต์บรรทัดคำสั่ง

รองรับทั้งรูปแบบ `--option <value>` และ `--option=<value>`:

| ตัวเลือก | คำอธิบาย |
| --- | --- |
| `--config <path>` | โหลดการตั้งค่าจากไฟล์ XML `.exe.config` แบบกำหนดเส้นทางเอง |
| `--api-key <key>` | แทนที่ `AnthropicAuthToken` สำหรับการรันครั้งนี้ |
| `--base-url <url>` | แทนที่ `AnthropicBaseUrl` สำหรับการรันครั้งนี้ |
| `--openrouter-api-key <key>` | แทนที่ `OpenRouterApiKey` สำหรับการรันครั้งนี้ (ใช้กับ DeepSeek Harness) |
| `--openrouter-base-url <url>` | แทนที่ `OpenRouterBaseUrl` สำหรับการรันครั้งนี้ (ใช้กับ DeepSeek Harness) |
| `--opus-model <model>` | แทนที่ `DefaultOpusModel` สำหรับการรันครั้งนี้ |
| `--sonnet-model <model>` | แทนที่ `DefaultSonnetModel` สำหรับการรันครั้งนี้ |
| `--haiku-model <model>` | แทนที่ `DefaultHaikuModel` สำหรับการรันครั้งนี้ |
| `--subagent-model <model>` | แทนที่ `SubagentModel` สำหรับการรันครั้งนี้ |
| `--skip-prereqs` | ข้ามการตรวจสอบเครื่องมือนักพัฒนาและ CLI (Git, PowerShell 7, Windows Terminal, VS Code, Node.js, `gh`, `glab`, `bdata`) |
| `--skip-extended-tools` | ข้าม extended toolchain (toolchain ภาษา, แพ็กเกจ npm/Python, LSP runtime, PostgreSQL, pgAdmin) |
| `--skip-deepseek-harness` | ข้ามการติดตั้ง/ตั้งค่า DeepSeek Harness (`dsh`) และ OpenRouter |
| `--only-deepseek-harness` | ติดตั้ง/ตั้งค่าเฉพาะ DeepSeek Harness (`dsh`) แล้วออก |
| `--skip-antigravity` | ข้ามการติดตั้ง/ซิงก์ Antigravity CLI (`agy`) |
| `--uninstall` | ถอนการติดตั้งเฉพาะคอมโพเนนต์ที่บันทึกไว้ใน `install-state.json` (และรายการ Antigravity CLI ที่ตัวติดตั้งนี้ติดตั้ง) |
| `--only-extended <match>` | ติดตั้งหรือแสดงตัวอย่างเครื่องมือ extended หนึ่งรายการที่ตรงกันซึ่งใช้ winget แล้วออก |
| `--only-antigravity` | ติดตั้ง/ซิงก์สกิลและปลั๊กอิน Antigravity CLI เท่านั้นแล้วออก |
| `--skip-shell-customization` | ข้าม Cascadia Code Nerd Font, ธีม Oh My Posh M365Princess และการตั้งค่าโปรไฟล์ |
| `--only-shell-customization` | ติดตั้ง/ตั้งค่า Nerd font, ธีม Oh My Posh และโปรไฟล์เท่านั้นแล้วออก |
| `--install-wsl` | เปิดใช้การติดตั้ง/ตรวจสอบ WSL 2 และ Ubuntu WSL (`--install-ubuntu-wsl` เป็นชื่อพ้อง) |
| `--wsl-distro <name>` | แทนที่ชื่อดิสโทร WSL (ค่าเริ่มต้น: `Ubuntu`; หมายความรวมถึง `--install-wsl`) |
| `--skip-wsl` | ปิดการติดตั้ง WSL และ Ubuntu WSL แม้จะเปิดไว้ใน `.exe.config` |
| `--update-only` | รีเฟรชข้อกำหนดเบื้องต้นที่มีอยู่, อัปเดต Claude Code, ซิงก์ปลั๊กอิน และใช้การตั้งค่าผู้ใช้ซ้ำ |
| `--unattended` | รันแบบไม่โต้ตอบ โดยไม่มีคำถามบนคอนโซลหรือหยุดรอเมื่อออก |
| `--dry-run` | แสดงตัวอย่างทุกการกระทำที่วางแผนไว้ โดยไม่แก้ไขดิสก์ โปรไฟล์ผู้ใช้ หรือรีจิสทรี |
| `--generate-config [path]` | เขียนเทมเพลต `.exe.config` เริ่มต้นที่สะอาด (ค่าเริ่มต้นคือ `<executable>.exe.config`) แล้วออก |
| `--help`, `-h`, `/?` | แสดงความช่วยเหลือการใช้งาน CLI แล้วออก |

### ตัวอย่าง

```powershell
# การติดตั้งแบบโต้ตอบมาตรฐาน
.\ClaudeCodeInstaller.exe

# แสดงตัวอย่างทุกการกระทำอย่างปลอดภัยโดยไม่มีการเปลี่ยนแปลง
.\ClaudeCodeInstaller.exe --dry-run --unattended

# การติดตั้งแบบเงียบพร้อมระบุ API key และโมเดล Opus ที่กำหนดเอง
.\ClaudeCodeInstaller.exe --api-key "<YOUR_API_KEY>" --opus-model "thinkingmachines/inkling-2-small:floor" --unattended

# ติดตั้ง/ตั้งค่าเฉพาะ DeepSeek Harness พร้อม OpenRouter API key
.\ClaudeCodeInstaller.exe --only-deepseek-harness --openrouter-api-key "sk-or-..."

# แก้ไขการตั้งค่า DeepSeek Harness ด้วยตนเองได้ที่
#   %USERPROFILE%\.dsh\profiles\web\cordis.patch.yml   (providers.openrouter / models)
#   %USERPROFILE%\.dsh\.credentials.yaml               (refs.OPENROUTER_API_KEY)
#   %USERPROFILE%\.dsh\skills\                         (skills ที่ mirror จาก Claude Code)
# แล้วเปิด Web UI ด้วย: dsh web

# อัปเดต Claude Code, marketplace, ปลั๊กอิน และการตั้งค่าผู้ใช้เท่านั้น
.\ClaudeCodeInstaller.exe --update-only

# สร้างไฟล์ config ประกอบเริ่มต้นใหม่ที่สะอาด
.\ClaudeCodeInstaller.exe --generate-config
```

---

## การ build และการลงลายเซ็น Authenticode (`build-and-sign.ps1`)

### ข้อกำหนดเบื้องต้น

- **.NET 10 SDK** (`dotnet` 10.0+)
- **Windows SDK `signtool.exe`** (อยู่บน `PATH`, `C:\signtool\signtool.exe`, หรือ `C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe`)
- **SafeNet USB Hardware Token** + **Thales SafeNet Authentication Client** (`SACMonitor.exe` ต้องรันอยู่เพื่อให้ใบรับรอง code-signing ถูกส่งต่อไปยัง `CurrentUser\My`)

### การลงลายเซ็นด้วย USB Token แบบโต้ตอบ (แนะนำ)

เสียบ SafeNet USB token แล้วรัน `build-and-sign.ps1` (ใช้ได้ทั้งใน `pwsh.exe` และ `powershell.exe`) SafeNet Authentication Client จะถาม PIN ของ hardware token แบบโต้ตอบ:

```powershell
.\build-and-sign.ps1
```

### การลงลายเซ็นแบบ headless / อัตโนมัติผ่าน `ETOKEN_PIN` (Jsign PKCS#11)

สำหรับการลงลายเซ็นแบบอัตโนมัติหรือไม่โต้ตอบ (เหมือนใน `rus-pdf-editor`) `build-and-sign.ps1` จะตรวจ `$env:ETOKEN_PIN` (หรือ `-TokenPin`, `$env:USB_TOKEN_PIN`, หรือ Windows DPAPI store ที่ `%APPDATA%\rus-pdf\etoken-pin.dpapi`) เมื่อมี PIN แล้วจะลงลายเซ็นผ่าน Jsign (`--storetype ETOKEN --storepass env:ETOKEN_PIN`) เพื่อไม่ให้ PIN ปรากฏบนบรรทัดคำสั่ง และจะหยุดทันทีโดยไม่ลองซ้ำหากการลงลายเซ็นล้มเหลว เพื่อไม่ให้ hardware token ถูกล็อก:

```powershell
# ตัวเลือก A: ตัวแปรสภาพแวดล้อมระดับเซสชัน (ห้าม commit PIN ลง source control!)
$env:ETOKEN_PIN = Read-Host -Prompt "Enter SafeNet eToken PIN"
.\build-and-sign.ps1
Remove-Item Env:\ETOKEN_PIN

# ตัวเลือก B: build และทดสอบในเครื่องแบบไม่ได้ลงลายเซ็น
.\build-and-sign.ps1 -SkipSign
```

### พารามิเตอร์ของ `build-and-sign.ps1`

| พารามิเตอร์ | ค่าเริ่มต้น | คำอธิบาย |
| --- | --- | --- |
| `-Configuration` | `"Release"` | คอนฟิกูเรชัน MSBuild (`Release` หรือ `Debug`) |
| `-Runtime` | `"win-x64"` | .NET Runtime Identifier (`RID`) สำหรับการ publish แบบ self-contained |
| `-OutputDir` | `.\dist` | โฟลเดอร์ปลายทางสำหรับ `ClaudeCodeInstaller.exe` และ `ClaudeCodeInstaller.exe.config` |
| `-CertThumbprint` | `""` (ค้นหาอัตโนมัติ) | ระบุ SHA-1 thumbprint ทับเอง เมื่อเว้นว่างจะค้นหาใบรับรอง Code Signing ที่ถูกต้องและไม่ใช่ self-signed (`EKU 1.3.6.1.5.5.7.3.3` + `HasPrivateKey`) ใน `CurrentUser\My` ก่อน แล้วจึงตรวจ `LocalMachine\My` |
| `-CertSubjectMatch` | `""` | ตัวกรอง substring แบบไม่สนตัวพิมพ์เล็ก/ใหญ่บน Subject ของใบรับรอง (ไม่บังคับ) |
| `-CertAlias` | `$env:CSC_ALIAS` | แทนที่ alias ใบรับรอง Jsign PKCS#11 (ไม่บังคับ; ค่าเริ่มต้นใช้ CN ของใบรับรองที่ค้นพบเมื่อจำเป็น) |
| `-TokenPin` | `$env:ETOKEN_PIN` / DPAPI | PIN ของ SafeNet eToken (ไม่บังคับ; fallback ไปที่ `$env:USB_TOKEN_PIN` แล้วจึง `%APPDATA%\rus-pdf\etoken-pin.dpapi`) |
| `-PinDpapiPath` | `%APPDATA%\rus-pdf\etoken-pin.dpapi` | เส้นทางไปยังไฟล์ PIN ของ eToken ที่เข้ารหัสด้วย Windows DPAPI |
| `-JsignJar` | `$env:JSIGN_JAR` | เส้นทางเจาะจงไปยัง `jsign-7.6.jar` (ไม่บังคับ; ค้นหาอัตโนมัติหรือดาวน์โหลดพร้อมตรวจสอบ SHA-256) |
| `-TimestampServers` | DigiCert, Sectigo, GlobalSign | รายการ URL ของเซิร์ฟเวอร์ timestamp แบบ RFC3161 SHA-256 ตามลำดับ (failover เฉพาะขั้นตอน timestamp หากการลงลายเซ็นหลักสำเร็จแล้ว) |
| `-SkipTests` | `$false` | ข้ามการรัน `dotnet test` ก่อน publish |
| `-SkipSign` | `$false` | build และ publish โดยไม่ลงลายเซ็น Authenticode |

### การตรวจสอบลายเซ็นด้วยตนเอง

```powershell
signtool.exe verify /pa /v .\dist\ClaudeCodeInstaller.exe
Get-AuthenticodeSignature .\dist\ClaudeCodeInstaller.exe | Format-List *
```
