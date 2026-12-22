# How many people use it

NitroLite does **no usage tracking**: no counter and no analytics. The only download numbers are the ones GitHub already
keeps, and `scripts/stats.ps1` prints them:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\stats.ps1
```

It shows downloads per release (public) and the 14-day repository traffic — views, unique visitors, clones — which
GitHub returns only to the repository owner. Requires the [GitHub CLI](https://cli.github.com) and a one-time
`gh auth login`.

## What NitroLite does send

- **The update check** asks GitHub for the latest release. You can turn it off in Settings.
- **A failure report.** While the update check is on, a laptop whose firmware ignores a write (a fan or mode setting, the
  keyboard colour) sends one small diagnostic report for each control that failed, to
  `https://nitro-telemetry.canerozturk.workers.dev/report`. It contains the model, the board, the BIOS version, the
  control and transport that failed, the names of the WMI methods the board offers and the time. Every report the
  server answers is a line in the log.

With the update check off, no failure report is sent.

---

[< Back to Home](https://github.com/canerztk8/NitroLite/wiki)
