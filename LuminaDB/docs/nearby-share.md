# Nearby Share

Open **Nearby Share** from Today, Projects, Import or Backups. Select the Wi-Fi or Ethernet adapter both devices use, pick 15, 30 or 60 minutes and choose **Start nearby session**.

- **Phone or laptop:** Scan the QR code or open the complete copied link. Nothing is shared until you add it to the invite.
- **Another LuminaDB PC:** On the host, choose **Enable PC pairing for 2 min**. On the other PC, open **Connect from this PC → Find nearby PCs**. Match the address displayed by the host, then enter the one-time code the host gives you. If discovery is blocked, open the copied link instead.
- **Send:** Pick a file or enter text. Menus can prepare the selected database dump, project pack, existing diagram export, Notebook selection, backup, or an already-running Live Demo link. A dump or pack can contain real database records. Review what you are sending; a pack’s standard exclusions do not identify every possible hard-coded secret.
- **Receive:** Enable incoming files during a session. SQL, CSV, XLSX and ZIP wait for your approval. **Save as…** opens the Windows file picker. Pick any writable folder and a file name. Cancel leaves the item pending and existing files are never replaced. Earlier downloads saved to Received are still reachable from Import. Previewing SQL, CSV or XLSX in Import is a separate choice. The upload itself never runs SQL, unpacks a project, or launches a file.
- **Limits:** 32 MB per file, 8 items and 64 MB per tray. Pending uploads are held in memory and discarded when the session ends. Already saved files and completed downloads are not revoked.
- **Stop:** End the session manually, close the main LuminaDB window, or let the timer expire. Closing just the Nearby Share panel while the main window stays open leaves it running until expiry.

Nearby Share uses plain HTTP on a private IPv4 network; the link and transfer contents are **not encrypted**. Use only a trusted network. Anyone holding the link can read your outgoing items. The invite is not published, sent to a cloud service or included in discovery broadcasts. Discovery is active only when enabled by the host and is separate from normal QR/link sharing. Guest Wi-Fi, client isolation, VPNs and the Windows firewall can block transfers; LuminaDB does not configure the firewall or expose MariaDB or your web root to make sharing work.

