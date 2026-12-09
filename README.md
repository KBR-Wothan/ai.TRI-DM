# AI.tri datamanager

Ein Zwei-Fenster-Dateimanager für Windows (später auch macOS), gebaut mit .NET 10 und Avalonia.
Two-panel file manager for Windows (macOS later), built with .NET 10 and Avalonia.

Stand 1 (Version 0.1.0): Gerüst. Die Oberfläche ist noch ein leeres Fenster.

## Voraussetzung

- Zum Starten: .NET 10 Runtime (Desktop)
- Zum Bauen: .NET 10 SDK

## Bauen

```
build.cmd
```

erzeugt den portablen Ordner `publish\AI.tri` (framework-abhängig, ReadyToRun, ohne Installer).
Tests: `powershell -NoProfile -File tools\test.ps1` (spiegelt in einen lokalen Ordner und führt die Tests dort aus).

Texte stehen im Quelltext deutsch; Englisch liegt in `src\Aitri.Core\lang\en.txt`. Nach Textänderungen `powershell -NoProfile -File tools\lang.ps1` ausführen.

## Lizenz

MIT, siehe `LICENSE`. Fremdlizenzen: `THIRD-PARTY-NOTICES.md`.
