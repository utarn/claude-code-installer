# Claude Code Auto-Installer (`ClaudeCodeInstaller.exe`)

Self-contained single-file Windows x64 installer and configurator for **Claude Code** and a complete developer workstation setup, built on .NET 10 (`net10.0-windows`).

---

## What `ClaudeCodeInstaller.exe` Installs & Configures

Running `ClaudeCodeInstaller.exe` executes an idempotent 5-step pipeline:

1. **API Key & Credentials**
   - Resolves `ANTHROPIC_AUTH_TOKEN` from `--api-key`, `<executable>.exe.config` (`AnthropicAuthToken`), an existing `~/.claude/settings.json`, or an interactive masked console prompt (skipped automatically when `--unattended` is set).
2. **Windows Developer Prerequisites, CLIs, Optional WSL & Terminal Profile**
   - Installs (or upgrades in `--update-only` mode) **Git for Windows** (`Git.Git`), **PowerShell 7** (`Microsoft.PowerShell`), **Windows Terminal** (`Microsoft.WindowsTerminal`), **Visual Studio Code** (`Microsoft.VisualStudioCode`), **Node.js LTS** (`OpenJS.NodeJS.LTS`), **GitHub CLI** (`gh` / `GitHub.cli`), and **GitLab CLI** (`glab` / `GLab.GLab`) via `winget`, with automatic fallback to direct HTTPS silent installers/archives if `winget` is unavailable.
   - Installs (or upgrades) the **Bright Data CLI** (`bdata`) globally via `npm install -g @brightdata/cli`.
   - Supports optional **WSL 2** and **Ubuntu WSL** installation (`--install-wsl` / `--wsl-distro <name>` or `InstallWsl=true` in `.exe.config`).
   - Configures **Windows Terminal** (`settings.json` for both Microsoft Store/MSIX and unpackaged installs) so PowerShell 7 is the `defaultProfile`.
   - Non-destructively appends `ccc` and `cccc` shortcut functions to `Documents\PowerShell\Microsoft.PowerShell_profile.ps1`:
     - `ccc` → `claude --dangerously-skip-permissions @args`
     - `cccc` → `claude --dangerously-skip-permissions --continue @args`
3. **Claude Code Native CLI (`claude`)**
   - Installs Claude Code via the official PowerShell installer (`https://claude.ai/install.ps1`, with fallback to `https://claude.ai/install.cmd` and `winget` `Anthropic.ClaudeCode`), or updates an existing installation (`claude update`).
   - Ensures `%USERPROFILE%\.local\bin` is registered on both the persistent User `PATH` and current process `PATH`.
4. **`~/.claude/settings.json`, `~/.claude.json` Onboarding & User Rules**
   - Creates a timestamped backup of any existing `~/.claude/settings.json` under `~/.claude/backups/settings.json.<yyyyMMdd-HHmmss>.bak` before merging.
   - Non-destructively merges endpoint URL, auth token, timeout, Opus/Sonnet/Haiku/Subagent model routing, thinking/effort preferences, feature toggles, `permissions.deny` (preserving existing `permissions.allow` rules), `modelSettings`, `extraKnownMarketplaces`, and `enabledPlugins` into `~/.claude/settings.json`.
   - Marks onboarding complete in `~/.claude.json` (`"hasCompletedOnboarding": true`, `"installMethod": "native"`).
   - Seeds user-level rules and documentation lookup skills under `~/.claude/` (creating timestamped backups under `~/.claude/backups/` if existing files differ in content):
     - `~/.claude/rules/context7.md` (Context7 live library documentation lookup rule)
     - `~/.claude/rules/gitlab-mr-waiting.md` (active GitLab MR/pipeline polling rule)
     - `~/.claude/rules/web-search.md` (`bdata` CLI web search rule)
     - `~/.claude/rules/model-routing.md` (Opus reserved for design/graphics; Sonnet for everything else, including coding)
     - `~/.claude/skills/find-docs/SKILL.md` (`find-docs` skill powered by `npx ctx7@latest`)
5. **Plugin Marketplaces, `utarn-skills@utarn` & Official Claude Code Plugins**
   - Registers configured GitHub marketplaces (`utarn/engineer-skills`, `handgemacht-ai/done`), runs `claude plugin marketplace update`, installs or updates `utarn-skills@utarn` first followed by all configured official and third-party plugins (including `brightdata-plugin@claude-plugins-official`) in `user` scope, and disables unwanted plugins listed in `DisabledPlugins`.

---

## Distribution & Configuration Precedence

### Shipping the Installer

Distribute the two published files in `dist\` together in the same folder:

```text
ClaudeCodeInstaller.exe
ClaudeCodeInstaller.exe.config
```

### Configuration Precedence & Fallback Behavior

Settings are resolved in the following priority order (highest to lowest):

1. **Command-line arguments** (e.g., `--api-key`, `--base-url`, `--opus-model`, `--config <path>`)
2. **Companion XML configuration file** (`<executable>.exe.config`)
3. **Compiled built-in defaults** (`DefaultValues`)

Fallback guarantees:

- **Missing or incomplete `.exe.config`**: If `ClaudeCodeInstaller.exe.config` is omitted, deleted, or malformed—or if individual `<add key="..." />` entries are removed or left blank—the installer logs a non-fatal notice and falls back cleanly to its compiled defaults (`AnthropicAuthToken` intentionally defaults to `""` so users are prompted interactively unless overridden).
- **Renamed executable**: Config lookup dynamically resolves `<ProcessPath>.config`. If you rename `ClaudeCodeInstaller.exe` to `TeamClaudeSetup.exe`, rename the companion file to `TeamClaudeSetup.exe.config` (or run `TeamClaudeSetup.exe --generate-config` to emit a clean default config file matching the new executable name).

---

## `<executable>.exe.config` Reference

All keys reside under `<configuration><appSettings>` in `ClaudeCodeInstaller.exe.config`:

### 1. API Endpoint & Authentication

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `AnthropicBaseUrl` | `string` | `https://openrouter.ai/api` | Base URL written to `env.ANTHROPIC_BASE_URL` in `~/.claude/settings.json`. |
| `AnthropicAuthToken` | `string` | `""` | API auth token (`env.ANTHROPIC_AUTH_TOKEN`). Leave empty `""` to prompt interactively or reuse an existing token. |
| `ApiTimeoutMs` | `int` | `3000000` | Request timeout in milliseconds (`env.API_TIMEOUT_MS`, `3000000` = 50 minutes). |

### 2. Model Routing & Context Window Settings

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `DefaultOpusModel` | `string` | `thinkingmachines/inkling-2-small:floor` | Model mapped to `env.ANTHROPIC_DEFAULT_OPUS_MODEL`. |
| `DefaultSonnetModel` | `string` | `deepseek/deepseek-v4.1-flash-1214` | Model mapped to `env.ANTHROPIC_DEFAULT_SONNET_MODEL`. |
| `DefaultHaikuModel` | `string` | `deepseek/deepseek-v4.1-flash-1214` | Model mapped to `env.ANTHROPIC_DEFAULT_HAIKU_MODEL`. |
| `SubagentModel` | `string` | `deepseek/deepseek-v4.1-flash-1214` | Model mapped to `env.CLAUDE_CODE_SUBAGENT_MODEL`. |
| `DisableUnknownModelWindowEnforcement` | `bool` | `true` | Sets `env.CLAUDE_CODE_DISABLE_UNKNOWN_MODEL_WINDOW_ENFORCEMENT` (`"true"`/`"false"`). |

### 3. Claude Code Preferences (`~/.claude/settings.json` & `~/.claude.json`)

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `PrimaryModel` | `string` | `opus` | Active primary model tier or ID (`model`). |
| `EffortLevel` | `string` | `xhigh` | Default reasoning effort (`low`, `medium`, `high`, `xhigh`). |
| `AlwaysThinkingEnabled` | `bool` | `true` | Enables extended thinking by default (`alwaysThinkingEnabled`). |
| `DisableClaudeAiConnectors` | `bool` | `true` | Sets `disableClaudeAiConnectors`. |
| `DisableBundledSkills` | `bool` | `true` | Sets `disableBundledSkills`. |
| `DisableRemoteControl` | `bool` | `true` | Sets `disableRemoteControl`. |
| `DisableWorkflows` | `bool` | `true` | Sets `disableWorkflows`. |
| `DisableArtifact` | `bool` | `true` | Sets `disableArtifact`. |
| `AutoUpdatesChannel` | `string` | `latest` | Release update channel (`latest` or `stable`). |
| `TuiMode` | `string` | `default` | Terminal UI mode (`tui`). |
| `SkipDangerousModePermissionPrompt` | `bool` | `true` | Skips confirmation prompt when launching with `--dangerously-skip-permissions`. |
| `Theme` | `string` | `dark` | Claude Code color theme (`theme`). |
| `AutoCompactEnabled` | `bool` | `true` | Enables automatic context compaction (`autoCompactEnabled`). |
| `DeniedPermissions` | `csv` | `EnterPlanMode,ExitPlanMode,DesignSync,NotebookEdit,SendMessage,PushNotification,RemoteTrigger,ReportFindings,ScheduleWakeup,AskUserQuestion,CronCreate,CronDelete,CronList` | Comma-separated tool names written to `permissions.deny`. |
| `ModelSettingsJson` | `json` | `{"deepseek/deepseek-v4.1-flash-1214":{"effortLevel":"medium"},"glm-latest":{"effortLevel":"high"},"gemini-3.7-flash":{"effortLevel":"high"}}` | JSON object deep-merged into `modelSettings`. |

### 4. Plugin Marketplaces & Plugins

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `Marketplaces` | `semicolon list` | `utarn=utarn/engineer-skills;done=handgemacht-ai/done` | Semicolon-separated `name=owner/repo` GitHub plugin marketplaces. |
| `EnabledPlugins` | `csv` | `utarn-skills@utarn,done@done,pyright-lsp@claude-plugins-official,clangd-lsp@claude-plugins-official,rust-analyzer-lsp@claude-plugins-official,frontend-design@claude-plugins-official,superpowers@claude-plugins-official,playwright@claude-plugins-official,typescript-lsp@claude-plugins-official,php-lsp@claude-plugins-official,code-review@claude-plugins-official,github@claude-plugins-official,csharp-lsp@claude-plugins-official,brightdata-plugin@claude-plugins-official` | Comma-separated `plugin@marketplace` IDs installed/updated and enabled in `user` scope (`utarn-skills@utarn` runs first). |
| `DisabledPlugins` | `csv` | `gopls-lsp@claude-plugins-official,jdtls-lsp@claude-plugins-official,kotlin-lsp@claude-plugins-official,swift-lsp@claude-plugins-official,lua-lsp@claude-plugins-official,ruby-lsp@claude-plugins-official,liquid-lsp@claude-plugins-official,skill-creator@claude-plugins-official,claude-md-management@claude-plugins-official,code-simplifier@claude-plugins-official,feature-dev@claude-plugins-official,security-guidance@claude-plugins-official` | Comma-separated `plugin@marketplace` IDs marked `false` in `enabledPlugins` and disabled if currently active in `user` scope. |

### 5. Installation & Configuration Step Toggles

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `InstallGit` | `bool` | `true` | Check and install/upgrade Git for Windows. |
| `InstallPowerShell7` | `bool` | `true` | Check and install/upgrade PowerShell 7 (`pwsh`). |
| `InstallWindowsTerminal` | `bool` | `true` | Check and install/upgrade Windows Terminal (`wt`). |
| `InstallVSCode` | `bool` | `true` | Check and install/upgrade Visual Studio Code (`code`). |
| `InstallNodeJs` | `bool` | `true` | Check and install/upgrade Node.js LTS (`node` / `npm`). |
| `InstallGitHubCli` | `bool` | `true` | Check and install/upgrade GitHub CLI (`gh`). |
| `InstallGitLabCli` | `bool` | `true` | Check and install/upgrade GitLab CLI (`glab`). |
| `InstallBrightDataCli` | `bool` | `true` | Check and install/upgrade Bright Data CLI (`bdata`) globally via `npm`. |
| `BrightDataCliPackage` | `string` | `@brightdata/cli` | npm package installed globally for the `bdata` CLI. |
| `InstallWsl` | `bool` | `false` | Opt-in WSL 2 platform check/installation (also enabled via `--install-wsl`). |
| `InstallUbuntuWsl` | `bool` | `true` | When `InstallWsl=true`, install/check the configured Ubuntu WSL distribution (`--no-launch`). |
| `WslDistroName` | `string` | `Ubuntu` | WSL distribution name passed to `wsl --install -d <name> --no-launch`. |
| `InstallClaudeCode` | `bool` | `true` | Install or update the native Claude Code CLI (`claude`). |
| `InstallExtendedToolchain` | `bool` | `true` | Check and install the extended toolchain from the four provisioning blocks (Python/uv, Go, Rust, C/C++ toolchains, npm/Python packages, CLI/document tools, Chrome/Playwright, LSP runtimes, PostgreSQL, pgAdmin). Existing components of any version are skipped; missing components get the latest stable release. |
| `InstallAntigravityCli` | `bool` | `true` | Install Google Antigravity CLI (`agy`) if missing, mirror Claude Code global skills/rules into `~/.gemini/config/`, and run `agy plugin import claude --force` to import enabled Claude Code plugins. |
| `InstallShellCustomization` | `bool` | `true` | Install Cascadia Code Nerd Font (CaskaydiaCove NF), install Oh My Posh, download the `M365Princess` theme, configure both PowerShell 5.1 and PowerShell 7 profiles, and set the Nerd Font as the Windows Terminal default font for both profiles. |
| `InstallAndUpdatePlugins` | `bool` | `true` | Register/refresh plugin marketplaces and install/update/disable configured plugins. |
| `InstallUserRules` | `bool` | `true` | Seed user rules (`context7.md`, `gitlab-mr-waiting.md`, `web-search.md`, `model-routing.md`) and `find-docs/SKILL.md`. |
| `ConfigureTerminalAndPwshProfile` | `bool` | `true` | Set Windows Terminal `defaultProfile` to PowerShell 7 and add `ccc`/`cccc` shortcuts. |

### 6. Installer Download URLs

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `ClaudeInstallScriptUrl` | `string` | `https://claude.ai/install.ps1` | PowerShell install script URL for fresh Claude Code CLI installations. |
| `VSCodeDownloadUrl` | `string` | `https://update.code.visualstudio.com/latest/win32-x64-user/stable` | Direct HTTPS fallback URL for the VS Code user installer. |

---

## Command-Line Arguments

Both `--option <value>` and `--option=<value>` forms are supported:

| Option | Description |
| --- | --- |
| `--config <path>` | Load settings from a custom `.exe.config` XML file path. |
| `--api-key <key>` | Override `AnthropicAuthToken` for this run. |
| `--base-url <url>` | Override `AnthropicBaseUrl` for this run. |
| `--opus-model <model>` | Override `DefaultOpusModel` for this run. |
| `--sonnet-model <model>` | Override `DefaultSonnetModel` for this run. |
| `--haiku-model <model>` | Override `DefaultHaikuModel` for this run. |
| `--subagent-model <model>` | Override `SubagentModel` for this run. |
| `--skip-prereqs` | Skip developer tools & CLI checks (Git, PowerShell 7, Windows Terminal, VS Code, Node.js, `gh`, `glab`, `bdata`). |
| `--skip-extended-tools` | Skip the extended toolchain (language toolchains, npm/Python packages, LSP runtimes, PostgreSQL, pgAdmin). |
| `--skip-antigravity` | Skip installing/syncing Antigravity CLI (`agy`). |
| `--uninstall` | Uninstall only components recorded in `install-state.json` (and Antigravity CLI items installed by this installer). |
| `--only-extended <match>` | Install or preview a single matching winget-backed extended tool and exit. |
| `--only-antigravity` | Install/sync Antigravity CLI skills and plugins only, then exit. |
| `--skip-shell-customization` | Skip Cascadia Code Nerd Font, Oh My Posh M365Princess theme, and profile setup. |
| `--only-shell-customization` | Install/configure Nerd font, Oh My Posh theme, and profiles only, then exit. |
| `--install-wsl` | Enable WSL 2 and Ubuntu WSL installation/check (`--install-ubuntu-wsl` is an alias). |
| `--wsl-distro <name>` | Override the WSL distribution name (default: `Ubuntu`; implies `--install-wsl`). |
| `--skip-wsl` | Disable WSL and Ubuntu WSL installation even if enabled in `.exe.config`. |
| `--update-only` | Refresh existing prerequisites, update Claude Code, sync plugins, and re-apply user settings. |
| `--unattended` | Run non-interactively without console prompts or exit pause. |
| `--dry-run` | Preview every planned action without modifying disk, user profile, or registry. |
| `--generate-config [path]` | Write a clean default `.exe.config` template (defaults to `<executable>.exe.config`) and exit. |
| `--help`, `-h`, `/?` | Display CLI usage help and exit. |

### Examples

```powershell
# Standard interactive installation
.\ClaudeCodeInstaller.exe

# Preview all actions safely with zero changes
.\ClaudeCodeInstaller.exe --dry-run --unattended

# Silent provisioning with an explicit API key and custom Opus model
.\ClaudeCodeInstaller.exe --api-key "<YOUR_API_KEY>" --opus-model "thinkingmachines/inkling-2-small:floor" --unattended

# Update Claude Code, marketplaces, plugins, and user settings only
.\ClaudeCodeInstaller.exe --update-only

# Regenerate a clean companion configuration file
.\ClaudeCodeInstaller.exe --generate-config
```

---

## Building & Authenticode Signing (`build-and-sign.ps1`)

### Prerequisites

- **.NET 10 SDK** (`dotnet` 10.0+)
- **Windows SDK `signtool.exe`** (on `PATH`, `C:\signtool\signtool.exe`, or `C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe`)
- **SafeNet USB Hardware Token** + **Thales SafeNet Authentication Client** (`SACMonitor.exe` running so the code-signing certificate is propagated to `CurrentUser\My`)

### Interactive USB Token Signing (Recommended)

Connect the SafeNet USB token and run `build-and-sign.ps1` (works in both `pwsh.exe` and `powershell.exe`). SafeNet Authentication Client will prompt interactively for the hardware token PIN:

```powershell
.\build-and-sign.ps1
```

### Headless / Automated Signing via `ETOKEN_PIN` (Jsign PKCS#11)

For automated or non-interactive signing (matching `rus-pdf-editor`), `build-and-sign.ps1` checks `$env:ETOKEN_PIN` (or `-TokenPin`, `$env:USB_TOKEN_PIN`, or the Windows DPAPI store at `%APPDATA%\rus-pdf\etoken-pin.dpapi`). When a PIN is available, it signs via Jsign (`--storetype ETOKEN --storepass env:ETOKEN_PIN`) so the PIN never appears on a command line, and aborts immediately without retrying if signing fails so the hardware token is never locked out:

```powershell
# Option A: Session-scoped environment variable (never commit PINs to source control!)
$env:ETOKEN_PIN = Read-Host -Prompt "Enter SafeNet eToken PIN"
.\build-and-sign.ps1
Remove-Item Env:\ETOKEN_PIN

# Option B: Unsigned local build & test verification
.\build-and-sign.ps1 -SkipSign
```

### `build-and-sign.ps1` Parameters

| Parameter | Default | Description |
| --- | --- | --- |
| `-Configuration` | `"Release"` | MSBuild configuration (`Release` or `Debug`). |
| `-Runtime` | `"win-x64"` | .NET Runtime Identifier (`RID`) for self-contained publish. |
| `-OutputDir` | `.\dist` | Output folder for `ClaudeCodeInstaller.exe` and `ClaudeCodeInstaller.exe.config`. |
| `-CertThumbprint` | `""` (auto-discover) | Explicit SHA-1 thumbprint override. When empty, auto-discovers a valid non-self-signed Code Signing certificate (`EKU 1.3.6.1.5.5.7.3.3` + `HasPrivateKey`) in `CurrentUser\My` then `LocalMachine\My`. |
| `-CertSubjectMatch` | `""` | Optional case-insensitive substring filter on the certificate Subject. |
| `-CertAlias` | `$env:CSC_ALIAS` | Optional Jsign PKCS#11 certificate alias override (defaults to the discovered certificate CN when needed). |
| `-TokenPin` | `$env:ETOKEN_PIN` / DPAPI | Optional SafeNet eToken PIN (falls back to `$env:USB_TOKEN_PIN`, then `%APPDATA%\rus-pdf\etoken-pin.dpapi`). |
| `-PinDpapiPath` | `%APPDATA%\rus-pdf\etoken-pin.dpapi` | Path to the Windows DPAPI-encrypted eToken PIN file. |
| `-JsignJar` | `$env:JSIGN_JAR` | Optional explicit path to `jsign-7.6.jar` (auto-discovered or downloaded with SHA-256 verification). |
| `-TimestampServers` | DigiCert, Sectigo, GlobalSign | Ordered RFC3161 SHA-256 timestamp server URLs (timestamp-only failover if primary signing succeeded). |
| `-SkipTests` | `$false` | Skip running `dotnet test` prior to publishing. |
| `-SkipSign` | `$false` | Build and publish without Authenticode signing. |

### Manual Signature Verification

```powershell
signtool.exe verify /pa /v .\dist\ClaudeCodeInstaller.exe
Get-AuthenticodeSignature .\dist\ClaudeCodeInstaller.exe | Format-List *
```
