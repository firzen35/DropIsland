# DropIsland

**A floating island that lives on your Windows desktop. Drop a file on it, and the file lands on your other PC.**

No app to open. No device to pick. No QR code to scan. Pair your PCs once with a 6-digit code, then just drag and drop, forever. Transfers are end-to-end encrypted by default, over your LAN/WiFi or Tailscale.

▶️ **[Watch the 45-second demo](https://github.com/firzen35/DropIsland/releases/download/v4.0/DropIsland-demo.mp4)**

## Why DropIsland

- **Always there.** The island sits on your desktop, ready before you even think about sending.
- **Two PCs, zero choices.** Drop straight onto the island. With more PCs, each one becomes a planet satellite around it. Drop on the planet, send to that PC.
- **Summon and hide.** Double-tap Ctrl to bring the island to front, double-tap again to tuck it away. The hotkey is yours to change.
- **Know the route before you drop.** A small badge under the island shows **WiFi** on the same network, **Tailscale** when you are away.
- **Paired once, trusted for good.** Pairing uses a 6-digit code with ECDH P-256 key exchange. A stranger on your WiFi cannot send you anything.
- **Encrypted end to end.** Every transfer is AES-256-CBC + HMAC-SHA256 (encrypt-then-MAC) with streaming SHA-256 integrity checks.
- **Queue, speed, ETA, cancel, resume.** Drop files back to back and they queue up. Click the island mid-transfer to see per-file speed and ETA, cancel one file, a batch, or everything, and retry. If the network drops, transfers resume from where they stopped; manual cancel cleans up temp files instantly.
- **Yours to tune.** Two island styles (black hole and storm), four sizes, idle opacity with live preview, start with Windows, notification sounds, receive folder, optional subfolder per sender, duplicate-name handling, and a large-file confirmation.
- **Featherweight.** One 1.07 MB executable, no installer, runs in the background on a fraction of a percent of CPU. No taskbar clutter.

## Get started

1. Run `DropIsland.exe` on both Windows PCs. No installer.
2. Right-click the island → **Pairing** → pick the waiting PC (or add one manually by IP or Tailscale hostname), then enter the 6-digit code shown on the other PC.
3. Drag a file or folder onto the island. Done.

## Download

Latest release for Windows 10 and 11 (requires .NET Framework 4.8, built into modern Windows): see the [Releases](https://github.com/firzen35/DropIsland/releases) page. One file, run it and go.

## Firewall

Allow inbound on Private/Domain profiles (or over Tailscale):

- **TCP 18793** — encrypted file/folder transfer
- **UDP 18794** — device discovery and 6-digit pairing

If PCs cannot see each other, check that your router does not isolate clients (guest WiFi often does) and that Windows treats the network as Private.

## Build from source

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This compiles `DropIsland.cs` with `assets\blackhole.png` and `assets\dropisland.ico` into a single standalone `DropIsland.exe` (about 1.07 MB). Use `-OutFile` to choose another output path.

Runtime files (`config.txt`, `notifications.txt`, `dropisland.log`) are created next to the executable and are covered by `.gitignore`.
