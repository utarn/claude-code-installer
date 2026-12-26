# CLAUDE.md

## Release runner machine

The private GitHub Actions runner `utarn-win_dell` runs on **win_dell** (`ssh win_dell`, `utarn@10.88.0.33`) — the Windows machine with the SafeNet eToken USB token plugged in for Authenticode signing:

| Identifier | Value |
| --- | --- |
| Runner agent name | `utarn-win_dell` |
| Runner agent ID | `22` |
| Runner install dir | `C:\actions-runner\claude-code-installer` |
| Runner work folder | `C:\actions-runner\claude-code-installer\_work` |
| Hostname (`COMPUTERNAME`) | `DESKTOP-KJU4I2F` |
| SMBIOS UUID | `4C4C4544-0059-3210-8051-B5C04F374A33` |
| SSH host | `win_dell` (`utarn@10.88.0.33`) |
| OS | Windows 11 Pro |
| Auto-start task | `GitHub Actions Runner - claude-code-installer` (at-logon, runs as `DESKTOP-KJU4I2F\utarn`) |
| Labels | `self-hosted`, `windows`, `x64`, `claude-installer` |

Repository: `utarn/claude-code-installer`.

Provision or move the runner onto a Windows host from an elevated PowerShell session:

```powershell
.\setup-windows-runner.ps1 -RunnerName utarn-win_dell
```

The script verifies signing prerequisites, installs the .NET 10 SDK when missing (the release workflow requires `10.x`), downloads and SHA-256-verifies the pinned Actions runner (`2.338.2`), registers it with the `claude-installer` label, creates the at-logon task as the current user (required so Jsign can read the user-scoped DPAPI PIN store), starts it, and waits until GitHub reports it online. It obtains the short-lived registration token through the host's authenticated `gh` CLI (or `-RegistrationToken` / `RUNNER_REGISTRATION_TOKEN`); pass `-RemoveRunnerName <old>` to delete an old registration once the new runner is online.

The previous `utarn-win11` runner (agent ID `2`, host `DESKTOP-9DC910S`) remains registered but offline; its scheduled task is disabled and it has no eToken attached. Do not enable it for signing unless the token is available there; run `setup-windows-runner.ps1` there if it is shared back to Win11 later.

## Code signing (Jsign 7.6 + SafeNet eToken)

Releases sign non-interactively with [Jsign](https://ebourg.github.io/jsign/) over the eToken's PKCS#11 interface, matching the RUS-PDF project:

```text
java -jar .cache\jsign\jsign-7.6.jar --storetype ETOKEN --storepass env:ETOKEN_PIN --alias "NEW TECHNOLOGY INFORMATION CO., LTD." ...
```

- Token: `SafeNet Token JC 0` (`C:\Windows\System32\eTPKCS11.dll`); certificate `NEW TECHNOLOGY INFORMATION CO., LTD.`, thumbprint `DA4AA465484078F864158A1ADA8C01C223227243`, valid until `2027-02-05`.
- PIN: `build-and-sign.ps1` uses `ETOKEN_PIN` when set, otherwise decrypts the user-scoped DPAPI store `%APPDATA%\rus-pdf\etoken-pin.dpapi`. On win_dell the DPAPI store exists for `utarn`; `ETOKEN_PIN` is not set persistently. The PIN never appears on a command line.
- Tooling on win_dell: .NET 10 SDK `10.0.405`, Java 21 (`C:\Program Files\Eclipse Adoptium\...`), `C:\signtool\signtool.exe`, and the SHA-256-pinned Jsign jar downloaded by `build-and-sign.ps1`.
- **PIN-failure stop rule (mandatory)**: if signing reports `CKR_PIN_INCORRECT`, `CKR_PIN_LOCKED`, `CKR_PIN_EXPIRED`, or `FailedLoginException`, stop immediately and ask the user to unlock/reset the eToken with SafeNet Authentication Client. Never retry automatically — each attempt spends a PIN try and three wrong attempts lock the token.
- Missing token: Jsign fails before PIN login with `keystore type 'ETOKEN' is not supported with security provider SunPKCS11-SafeNet eToken`. Check `Get-PnpDevice -PresentOnly`; this is not a PIN failure.

## Releasing a new version

Tag pushes matching `v*` trigger `.github/workflows/release.yml`, which runs on the `claude-installer` runner, builds, tests, Authenticode-signs with the SafeNet eToken, and publishes the four release assets (`ClaudeCodeInstaller.exe`, `ClaudeCodeInstaller.exe.config`, `ClaudeCodeInstaller-<tag>-win-x64.zip`, `SHA256SUMS.txt`).

Check the runner before relying on CI:

```powershell
gh api repos/utarn/claude-code-installer/actions/runners
```

The win_dell runner starts at logon and is normally online. If it is offline, start the task on win_dell (`Start-ScheduledTask -TaskName 'GitHub Actions Runner - claude-code-installer'`), or publish from win_dell directly:

1. Bump `<Version>` in `src/ClaudeCodeInstaller/ClaudeCodeInstaller.csproj`.
2. Run `./build-and-sign.ps1 -Configuration Release -Runtime win-x64 -Version <x.y.z>`. Signing resolves the eToken PIN from `%APPDATA%\rus-pdf\etoken-pin.dpapi` (Jsign headless mode); do not retry after a signing failure.
3. Verify the stamped version with `./dist/ClaudeCodeInstaller.exe --help` and the signature with `Get-AuthenticodeSignature dist\ClaudeCodeInstaller.exe`.
4. Commit the source changes plus the rebuilt `dist/` artifacts, tag `v<x.y.z>`, and push both.
5. Stage the same assets the workflow stages and run `gh release create <tag> ... --generate-notes`.

Security: the repository is public and the runner can access the code-signing token. Keep the workflow tag-only (`push.tags: v*`) and never add `pull_request` or fork-controlled triggers. Cancel any stale queued tag runs before putting a signing runner online; otherwise they can rebuild old tags with the workflow from their own commit and `--clobber` the published assets.
