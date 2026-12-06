# Self-Hosted Remote Control Web Portal (PWA)

Host your own password-protected web & mobile remote portal for **Roblox Fleet Studio** (`RobloxFleetManager`) on your own PC — accessible on your local network (LAN/Wi-Fi) or from anywhere over the internet using your own domain or free tunnel.

## Features
- **Password & Rate-Limit Protection** (`scrypt` + HMAC-signed `HttpOnly` session cookies, unique random password generated locally on first start inside `%LOCALAPPDATA%\RobloxFleetManager\remote-portal.json`).
- **Remote Account & Group Launcher** (launch/stop/restart accounts, search Roblox games, pick saved places).
- **Live HD Viewport Stream & Controls** (desktop mouse/keyboard + optional virtual touch joystick, jump/action buttons, tap-to-click, background message input mode so your desktop mouse stays free).
- **Remote Luau Script Studio** (browse, edit, save, and execute scripts on allowed accounts).
- **Installable Mobile Web App (PWA)** for Android & iOS browsers.

## Quick Start (Local / LAN)
1. Install **[Node.js](https://nodejs.org/)** (v18+ LTS).
2. Double-click **`Start-RemotePortal.bat`** (or run `HOST=0.0.0.0 PORT=8798 node server.js`).
3. Copy the **Initial login password** printed in the console.
4. Open `http://localhost:8798` on your PC (or `http://<YOUR-PC-LAN-IP>:8798` on your phone on the same Wi-Fi).

## Access From Anywhere (Optional)
- **Zero-Domain Free Quick Tunnel (Cloudflare):**
  ```powershell
  cloudflared tunnel --url http://127.0.0.1:8798
  ```
  *(Gives you a temporary `https://....trycloudflare.com` URL immediately.)*
- **Your Own Domain / Reverse Proxy:**
  Point your Cloudflare Tunnel, Caddy, Nginx, or Tailscale Funnel ingress at `http://127.0.0.1:8798`.
