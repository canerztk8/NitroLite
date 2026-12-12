# Reporting a bug

Open **Settings → Report a bug** and choose the kind of problem.

- **Application bug** opens a draft with the app version, operating system, laptop model and language.
- **Hardware issue** saves one Markdown file in the `Reports` folder, copies the report and opens a GitHub form. Describe the symptom, what you tried and what you expected. Review the newest `system-report-*.md`, then drag it into the report field. Wait for the upload to finish before submitting. If saving failed, paste the clipboard into a local text file and attach that file.

To inspect the report first, use **Settings → Diagnostic tools → Save system report (.md)**. **Open log folder** opens the application data directory. The report includes retained application logs and selected settings. Review it for private information before sharing. Creating a report does not upload it.

## Capture a useful example

Reproduce the problem once. Note the time, the power source, the setting you changed and what you observed on the laptop. For a fan issue, wait for a few sensor updates after the change. For a resume issue, create the report after waking the laptop, before restarting NitroLite. For a crash, reopen NitroLite and export promptly so the previous log is still available.

## Reading the report

- **Hardware commands** lists counts, response times, requests and outcomes. Compare the last available reading before a command with the next reading taken after it finished. An accepted write alone cannot confirm a physical change. Multiple writes may share the same next sample. Missing observations mean the regular polling loop did not supply a matching value.
- **Live telemetry** keeps the last 120 samples and session statistics. Raw WMI columns contain status/value pairs before filtering. The source columns distinguish firmware data, driver readings, estimates and fallbacks. Timestamps are UTC. Application logs use local time.
- **Windows details** include ACPI model IDs, Acer driver and service versions, WMI schemas, HID descriptor counts, power setting indexes on AC and battery, and matching application errors from the last 14 days. The report indicates unavailable or timed-out sections. A service binary version is available only for recognised local installation paths.
- **Suspend and resume** includes the last pre-sleep sample when available, early readings after wake and the first usable backend reading. It appears when Windows delivers a power event during the session.
- **Log summary** points to recent warnings and errors in the retained log below it. The current and previous logs are included when readable.

[Back to Home](https://github.com/canerztk8/NitroLite/wiki)
