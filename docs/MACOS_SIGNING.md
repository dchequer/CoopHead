# macOS Signing & Notarization (Future Work)

> **Status:** Parked until an Apple Developer Program membership is set up. Current releases (`v0.2.7+`) are ad-hoc signed (`--sign -`) and unnotarized, so macOS Gatekeeper blocks downloaded `.dmg` / `.app` bundles until the user trusts them locally.

---

## Current User Workaround (Unsigned Beta Downloads)

Users downloading `CoopHead-macOS.dmg` or `CoopHead.app.zip` from GitHub Releases can allow it locally in either way:

- **Terminal (clears quarantine before opening):**
  ```sh
  xattr -cr ~/Downloads/CoopHead-macOS.dmg
  ```
  *(Or `xattr -cr /Applications/CoopHead.app` if already copied/unzipped.)*
- **GUI:**
  1. Double-click `CoopHead-macOS.dmg` (or `CoopHead.app`) and click **Done** / **Cancel** on the Gatekeeper prompt (*do not* click Move to Trash).
  2. Open **System Settings → Privacy & Security**, scroll down to Security, and click **Open Anyway**.

---

## Apple Developer Program Cost & Eligibility

- **Standard individual membership:** **$99 USD / year** (local pricing varies by region).
- **Student / solo-developer discounts:** None. Apple does not offer student discounts or fee waivers for individual/solo accounts.

s*(Self-signed certificates created in Keychain Access only work on Macs where that root certificate is manually installed and trusted — they do not bypass Gatekeeper for other users.)*

---

## What Is Needed to Ship Gatekeeper-Clean Builds

Both **Developer ID signing** and **Apple Notarization + Stapling** are required — signing without notarization still triggers *"Apple cannot check it for malicious software"* on downloaded archives.

### 1. Apple Credentials & GitHub Secrets
1. Enroll in the **Apple Developer Program** ($99/year).
2. Create a **Developer ID Application** certificate and export it with its private key as a `.p12`.
3. Create an **App Store Connect API Key** (`.p8`) for `xcrun notarytool` (`NOTARY_KEY_ID`, `NOTARY_ISSUER_ID`, and the `.p8` contents).
4. Add repository secrets on `dchequer/CoopHead`:
   - `MACOS_CODESIGN_IDENTITY` (e.g., `Developer ID Application: <Name> (<TEAMID>)`)
   - `MACOS_CERTIFICATE_P12_BASE64`
   - `MACOS_CERTIFICATE_PASSWORD`
   - `MACOS_NOTARY_KEY_P8_BASE64`
   - `MACOS_NOTARY_KEY_ID`
   - `MACOS_NOTARY_ISSUER_ID`

### 2. Existing & Parked Code to Pick Up
- **`master` right now:**
  - `scripts/macos/build-launcher.sh` already uses `CODESIGN_IDENTITY` to run `codesign --force --deep --options runtime --timestamp` on `CoopHead.app` and `codesign --force --timestamp` on `CoopHead-macOS.dmg`.
  - `.github/workflows/release-draft.yml` passes `CODESIGN_IDENTITY: ${{ secrets.MACOS_CODESIGN_IDENTITY }}`, **but** does not yet import a `.p12` into a temporary keychain on `macos-latest` or run `notarytool` / `stapler`.
- **Prior reference on branch `park/mac-sign-dmg` (commit `e639d8b`):**
  - Implemented temporary Keychain setup in `release-draft.yml` + `--notarize` (`xcrun notarytool submit --wait`, `xcrun stapler staple`, `xcrun stapler validate`, and `spctl --assess`) in `scripts/macos/build-launcher.sh` and `scripts/macos/attach-release.sh`.
  - **Important difference for the current Avalonia (.NET 9) launcher:** `e639d8b` targeted the older single-binary Swift launcher. The current Avalonia `CoopHead.app` bundles `.NET 9` binaries and native libraries (`libAvaloniaNative.dylib`, `libHarfBuzzSharp.dylib`, `libSkiaSharp.dylib`, etc.) inside `Contents/MacOS/`, so picking up notarization later will also need:
    - Signing all nested Mach-O binaries / `.dylib`s inside `CoopHead.app` (not just the outer bundle) with `--options runtime --timestamp`.
    - An **entitlements plist** for .NET Hardened Runtime (such as `com.apple.security.cs.allow-jit` and `com.apple.security.cs.allow-unsigned-executable-memory` if required by the published .NET 9 runtime).
    - Note that `release-draft.yml` currently builds `osx-arm64`; consider `--universal` / dual-RID packaging if Intel Macs are supported later.

### 3. Verification Checklist When Enabling
- [ ] `codesign --verify --deep --strict dist/CoopHead.app` passes on CI.
- [ ] `xcrun stapler validate dist/CoopHead.app` and `xcrun stapler validate dist/CoopHead-macOS.dmg` pass.
- [ ] `spctl --assess --type execute --verbose dist/CoopHead.app` passes (`accepted`, source `Notarized Developer ID`).
- [ ] Fresh download of `CoopHead-macOS.dmg` and `CoopHead.app.zip` from a browser opens without Gatekeeper blocks on a clean Mac.
