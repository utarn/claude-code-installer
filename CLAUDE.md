# CLAUDE.md

## Release runner machine

The GitHub Actions self-hosted runner `utarn-win11` is **this machine**:

| Identifier | Value |
| --- | --- |
| Runner agent name | `utarn-win11` |
| Runner agent ID | `2` |
| Runner install dir | `C:\actions-runner\claude-code-installer` |
| Runner work folder | `C:\actions-runner\claude-code-installer\_work` |
| Hostname (`COMPUTERNAME`) | `DESKTOP-9DC910S` |
| SMBIOS UUID | `0BFB301D-AAB4-8C17-A3AF-04D9F5080AAF` |
| OS | Windows 11 Pro |
| Labels | `self-hosted`, `windows`, `x64`, `claude-installer` |

Repository: `utarn/claude-code-installer`.

## Releasing a new version

Tag pushes matching `v*` trigger `.github/workflows/release.yml`, which builds, tests, Authenticode-signs with the SafeNet eToken, and publishes the four release assets.

The runner is **offline by default**; check it before relying on CI:

```powershell
gh api repos/utarn/claude-code-installer/actions/runners
```

`"status": "offline"` means tag-triggered runs stay queued indefinitely. In that case publish from this machine directly:

1. Bump `<Version>` in `src/ClaudeCodeInstaller/ClaudeCodeInstaller.csproj`.
2. Run `./build-and-sign.ps1 -Configuration Release -Runtime win-x64 -Version <x.y.z>`. Signing resolves the eToken PIN from `%APPDATA%\rus-pdf\etoken-pin.dpapi` (Jsign headless mode); do not retry after a signing failure, because repeated attempts can lock the token PIN.
3. Verify the stamped version with `./dist/ClaudeCodeInstaller.exe --help` and the signature with `Get-AuthenticodeSignature dist\ClaudeCodeInstaller.exe`.
4. Commit the source changes plus the rebuilt `dist/` artifacts, tag `v<x.y.z>`, and push both.
5. Stage the same assets the workflow stages — `ClaudeCodeInstaller.exe`, `ClaudeCodeInstaller.exe.config`, `ClaudeCodeInstaller-<tag>-win-x64.zip`, `SHA256SUMS.txt` — and run `gh release create <tag> ... --generate-notes`.

When the runner later comes online, the queued workflow run rebuilds and re-uploads the assets for its tag with `gh release upload --clobber`.
