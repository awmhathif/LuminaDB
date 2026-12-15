# In-app updates

Open **Settings → About → Check for updates**. The app also checks GitHub for a stable release no more than once a day by default. Turn off **Check automatically once a day** to disable background requests; manual checks still work. No account, logs, device identifier or diagnostics are sent. A GitHub request still exposes ordinary connection metadata such as the IP address to GitHub.

When an update is available, it appears on **Today**. Open it to read its notes, open the release page, or skip that version. A development or portable copy can check and read release notes, but won't launch an in-place installer. Pre-release builds are not offered by the stable feed.

An installed copy with a pinned publisher key offers **Download verified installer** only when the release includes the matching Windows installer and its signed checksum manifest. Setup is a separate choice and still asks before installing. It uses the existing graceful shutdown, and updates program/engine binaries in place rather than importing, deleting or moving databases, projects or settings. Keep a current backup before updating database software.

## Publishing signed updates

Existing unsigned releases are not eligible for in-app setup. The public GitHub feed must contain a stable release; nothing here uploads or changes the old distribution. Existing copies without the updater or without the pinned key must first upgrade manually to a key-pinned build. It is not possible to bootstrap trust safely by downloading the publisher key from the same release as the installer.

1. Use a dedicated RSA signing certificate (2048–4096 bits) with its private key protected under CurrentUser\My on the publishing computer. Record its thumbprint. Back up the key securely. Don't commit or upload private key material.
2. Run **packaging\Sign-UpdateManifest.ps1 -CertificateThumbprint THUMBPRINT -PrintPublicKey**. It prints two PowerShell environment assignments. Run those assignments in the release build shell before running the existing **packaging\build.ps1**. Only the public key is embedded; it is not taken from an editable settings file or the network.
3. Set the application version before packaging. The GitHub stable tag must be **vMAJOR.MINOR.PATCH** (or **MAJOR.MINOR.PATCH**) and match both setup binaries. Build both installers with the normal process.
4. From the same machine run **packaging\Sign-UpdateManifest.ps1 -CertificateThumbprint THUMBPRINT -ReleaseVersion X.Y.Z -Directory PATH_TO_INSTALLERS**. This writes the version-bound **SHA256SUMS.txt** and its raw, detached **SHA256SUMS.sig**. Don't re-save the manifest afterward: the exact bytes are signed.
5. Publish the two setup executables, **SHA256SUMS.txt**, and **SHA256SUMS.sig** to the stable GitHub release. Use the normal release workflow, not a pre-release. Test in a disposable registered installation with backups before recommending the upgrade.

The installer carries a verifiable signature through the pinned release manifest. This is separate from Authenticode/Windows SmartScreen signing. If the publisher key changes, current builds will not trust the new key automatically.

