# Security Policy

## Reporting a Vulnerability

If you discover a security issue in RollClip, please include the affected version, Windows 11 build, affected component, and impact:

- Prefer opening a private [GitHub Security Advisory](https://github.com/wozeky/RollClip/security/advisories/new).
- If private advisories are unavailable, open an issue requesting a private contact channel without disclosing exploit details.
- Never post webhook URLs, private share links, personal clips, or full file paths containing usernames in public issues.

## Verifying Release Binaries

Windows release packages are published alongside matching `.sha256` checksum files:

```powershell
Get-FileHash .\RollClip-Setup-win-x64.exe -Algorithm SHA256
```

To check Authenticode signatures, inspect the **Digital Signatures** tab in File Properties or run `Get-AuthenticodeSignature .\RollClip-Setup-win-x64.exe` in PowerShell. Code signing depends on a valid certificate configured in the release environment (`SIGN_PFX_BASE64`); SHA-256 verification checks download integrity against the published release asset, not publisher identity.

## Privacy and Local-First Model

- Capture, library management, frame-accurate trimming, and MP4 export run 100% locally.
- Saved channel webhook URLs are encrypted at rest with Windows DPAPI (`DataProtectionScope.CurrentUser`).
- Auto-upload is disabled by default; remote uploads happen only when explicitly configured or triggered by the user.
- Update checks query the public GitHub Releases API and open the release page in your browser when you choose to download.
