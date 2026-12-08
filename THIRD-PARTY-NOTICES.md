# Third-party notices

## UltraVNC

- **Location:** `src/OnionProcOparetor.AgentTray/VncBundle/`
- **License:** GNU General Public License v2 (see `Licence.rtf` in the same folder)
- **Upstream source:** https://github.com/ultravnc/UltraVNC
- **Use:** The binaries are shipped unmodified. AgentTray starts `winvnc.exe` so the teacher's Console can view and control a student screen.

## Tailscale

The Agent installer can install the Tailscale client on student machines for a fallback network path. The installer file is **not** included in this repository; download it from https://tailscale.com/download and follow `src/OnionProcOparetor.Agent/TailscaleBundle/README.md`.

## noVNC and pako

- **Location:** `src/OnionProcOparetor.OnlineConsole/wwwroot/lib/novnc/`
- **License:** noVNC core under Mozilla Public License 2.0; the bundled pako library under the MIT License (see `LICENSE.txt` in that folder and `vendor/pako/LICENSE`)
- **Upstream source:** https://github.com/novnc/noVNC
- **Use:** The browser-side VNC viewer in OnlineConsole.

## NuGet packages

NuGet packages (ASP.NET Core, EF Core, ClosedXML, etc.) are restored at build time under their own licenses. See each project's `.csproj` for the list.
