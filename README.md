
<div align="center">

<img src="assets/curtain-logo.png" alt="Curtain app icon" width="92" />

# Curtain

### Privacy when you need it. Clarity when you don't.

A lightweight frosted-glass privacy shield for Windows. Cover one window, protect your whole desktop, or let Curtain step in automatically when you step away.

<p>
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square" />
  <img alt="WinUI 3" src="https://img.shields.io/badge/WinUI-3-536DFE?style=flat-square" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-6A4C93?style=flat-square" />
  <img alt="Stable 0.4.4" src="https://img.shields.io/badge/release-stable%200.4.4-2e8b57?style=flat-square" />
</p>

**[Download for Windows](https://curtain-updates.cheneylab.cn/beta/CurtainPrivacy-0.4.4-Setup.exe)** · **[GitHub Release](https://github.com/Cheney-0821/Curtain/releases/tag/v0.4.4)** · **[简体中文](README.zh-CN.md)**

<sub>Windows x64 · Stable release · Supports Windows 10 and Windows 11</sub>

</div>

---

<div align="center">
  <img src="assets/02-window-shield.png" alt="A fictional demo window protected by Curtain's frosted-glass overlay" width="920" />

  <sub>Real Curtain screenshot. The sample app, Project Nimbus, contains fictional content.</sub>
</div>

## One privacy tool, three simple ways to use it

<table>
  <tr>
    <td width="33%" align="center"><b>Pick a window</b></td>
    <td width="33%" align="center"><b>Toggle in one click</b></td>
    <td width="33%" align="center"><b>Shield the whole desktop</b></td>
  </tr>
  <tr>
    <td><img src="assets/01-picker.png" alt="Curtain highlighting a fictional window in window-selection mode" width="390" /></td>
    <td><img src="assets/03-window-shield-closeup.png" alt="Frosted protected window and compact top-edge handle" width="390" /></td>
    <td><img src="assets/04-fullscreen-privacy.png" alt="Curtain's full-screen privacy overlay on a Windows 11 desktop" width="390" /></td>
  </tr>
  <tr>
    <td>Hover to highlight a window, then click to add it to Curtain.</td>
    <td>Use the slim handle above a protected window to show or hide its contents.</td>
    <td>Cover your desktop with a single action, including connected displays.</td>
  </tr>
</table>

## Clock screen saver and schedules

Open the arrow beside **Protect entire screen** and choose **Show screen saver now**. The dashboard covers the selected displays with the local date and time. Each reported 5-hour or 7-day limit gets its own card with the used percentage, a progress bar and the reset time. Codex displays its recognized plan name. A Pro account that reports only a weekly limit shows **Codex · Pro** with its weekly usage. Reset times appear in local time when available. Use **Ctrl + Down** or the restore control in the upper quarter of the display to return.

**Token activity** switches between Codex and Claude Code. Codex shows account statistics and 52 weeks of daily token activity. Claude Code has no usage history endpoint, so its view counts output tokens from Claude Code logs on this PC, with local totals, peak day, active days and streaks. Curtain keeps the daily totals locally, so counted days remain after Claude Code removes old logs. Hover over a day to read its count or open the detail pane for the last 26 weeks. The pane switches between a dot grid and 3D columns that rise week by week, and adds the busiest day, average tokens per weekday and weekly totals. You can add a name and initials at the top of the screen saver in the screen saver settings. [View the interaction preview](assets/screen-saver-activity.zh-CN.gif)

The detail pane also has a **Storage** tab and its own Codex | Claude Code switch. It shows how much space the client's data folder uses on this PC: the total, a bar by category (chats, worktrees or file snapshots, visualizations, plugins and skills, other) and chat storage by month for Codex or by project for Claude Code. Projects are named after the working directory recorded in their session logs. Folders come from the `CODEX_HOME` and `CLAUDE_CONFIG_DIR` environment variables, or `.codex` and `.claude` in the current user's profile. Sizes are measured in the background while the pane is open, at most every ten minutes or when you select **Refresh**. Curtain only reads file sizes and never changes or deletes files. Previews with sample data: [detail pane](assets/screen-saver-details.zh-CN.png), [Storage tab for Codex and Claude Code](assets/screen-saver-storage.zh-CN.png).

Under **General → Screen saver**, select **Clock and usage** to use the dashboard for the main button, full-screen shortcuts and display-based idle protection. **Add schedule** lets you name a schedule, pick a local start time and select individual weekdays. Each entry can be edited, disabled or deleted. Schedules run while Curtain is open, use the manual display selection and skip occurrences during an existing protection session.

Curtain queries the locally signed-in clients for quota while the dashboard is visible, refreshing every five minutes or at an earlier known reset. The last reading is kept on this PC and appears as soon as the dashboard opens, then updates in place. Claude Code starts its client for each query, which usually takes a few seconds. Today's output token count beside the clock refreshes about once a minute from local session logs.

## Made for the moments you step away

Curtain can watch for a period of keyboard and mouse inactivity and start protection automatically. You choose both **when** and **what** to protect.

<table>
  <tr>
    <td width="48%" align="center"><img src="assets/05-idle-settings.png" width="440" alt="Real Curtain settings for automatic protection timeout and scope" /></td>
    <td valign="middle">
      <b>Automatic protection</b>
      <ul>
        <li>Choose 1, 3, 5 or 10 minutes of inactivity.</li>
        <li>Protect added windows, all displays, the primary display, or a specific secondary display.</li>
        <li>Automatic protection is off by default.</li>
        <li>Explicitly end a protection session; ordinary mouse movement won't instantly reveal everything.</li>
        <li>Manual window preferences are preserved when an automatic session ends.</li>
      </ul>
    </td>
  </tr>
</table>

## Designed to stay out of the way

- **Independent window controls.** Protect multiple chosen windows without blurring everything else.
- **Adjustable Gaussian blur.** Set a global default, then customize blur strength and click-through for individual windows.
- **Optional click-through.** Interact with the protected app while its blur overlay remains visible.
- **A small, responsive handle.** Quick to toggle, attached to the window as it moves or resizes.
- **Whole-desktop privacy.** Manual full-screen protection, including multi-monitor coverage.
- **Smart idle behavior.** Temporarily uncover an individual window during an idle-protection session; when the next idle threshold is reached, Curtain protects it again.
- **Updates without surprise restarts.** Check and download updates in the background; you decide when to install and restart.
- **Taskbar-friendly minimize.** Minimize Curtain to the taskbar; closing the window still sends it to the tray.
- **Saved app protection.** Curtain saves protection settings and clear areas for each app across restarts. Use **Remove protection** to clear them.
- **Diagnostics and feedback.** Keep local diagnostics, create a ZIP, and submit it only when you choose; a failed upload leaves the ZIP on your device.
- **Fullscreen controls.** Reveal the restore button from the upper quarter of the display; it fades after one second outside the area or without pointer movement.
- **Custom shortcuts.** `Ctrl+Down` toggles fullscreen protection and `Alt+S` starts window selection by default. Both can be changed. Optional mouse Back/Forward buttons are off by default.
- **Native Windows feel.** Built with WinUI 3 and Windows App SDK.

## Get started

1. **Download** the [Windows x64 stable installer](https://curtain-updates.cheneylab.cn/beta/CurtainPrivacy-0.4.4-Setup.exe). This installer is **not code-signed**; Windows may warn that its publisher is unrecognized. Verify the source and do not disable security protections just to install it.
2. **Launch Curtain** and choose **Add window** or **Protect entire screen**.
3. **Set your preferences** in Settings if you want Curtain to activate after inactivity.

> The source commit and installer SHA-256 for this release are recorded in the GitHub Release notes.

<details>
<summary><b>Keyboard shortcuts and compatibility</b></summary>

| Shortcut | Action |
|---|---|
| <kbd>Ctrl</kbd> + <kbd>↓</kbd> | Toggle fullscreen protection or end the current automatic protection session |
| <kbd>Alt</kbd> + <kbd>S</kbd> | Start window selection |

Both shortcuts are customizable. The mouse Back and Forward buttons can optionally toggle fullscreen protection and are off by default. The saved app rules persist and matching windows are rebound when an app starts again; the live list of individual windows is rebuilt from running applications.

Curtain targets Windows x64. The minimum supported Windows build is Windows 10 2004 (build 19041).

</details>

## What Curtain is — and isn't

Curtain is a **visual privacy overlay**, not a Windows sign-in lock or a defense against screenshots and screen recording.

## Feedback and open source

Curtain's source code is publicly available under **GPL-3.0-only**. Use [GitHub Issues](https://github.com/Cheney-0821/Curtain/issues) to report bugs or suggest improvements.

For a project-local Windows build, extract the .NET SDK into `.local/dotnet` and run `.\scripts\verify.ps1`. The build scripts keep NuGet packages, CLI caches and temporary files under `.local`. To run individual commands in the same environment, use `.\scripts\With-BuildEnvironment.ps1 { dotnet --info }`.

The stable installer and in-app update feed are hosted on the official update domain above. The [GitHub Release](https://github.com/Cheney-0821/Curtain/releases/tag/v0.4.4) includes release notes, the source commit, asset checksums, and GitHub-hosted downloads.

## License

Curtain's own code is licensed under **GPL-3.0-only**. See [LICENSE](LICENSE).
Third-party components retain their respective licenses. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and the archived texts in [licenses/third-party](licenses/third-party).

<sub>Curtain is an independent application and is not affiliated with or endorsed by Microsoft. Windows and other third-party marks and imagery belong to their respective owners. The real-world Windows 11 desktop screenshots are included solely to demonstrate Curtain running on Windows.</sub>
