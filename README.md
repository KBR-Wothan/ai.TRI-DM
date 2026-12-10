# ai.TRI DATAmanager

**ai.TRI DM** – ein Dateimanager mit zwei Panels im Stil der Commander-Programme, mit KI-gestützten Komfortfunktionen. Er vereint die beliebtesten Funktionen bekannter Commander-Programme mit Befehlspalette, Schnellsprung und Filter durch Lostippen, ist vollständig mit der Tastatur bedienbar und läuft ohne Installation aus einem Ordner.

Der Name geht auf Eitri zurück, den Zwergenschmied der nordischen Sage – ein Werkzeug, das Dateien bearbeitet und sicher verwahrt.

## Stand

Das Programm ist **im Aufbau**: Stand 1 (der Commander mit Panels, Tastatur, Befehlspalette und Dateioperationen) entsteht gerade und wird hier veröffentlicht, sobald er fertig ist. In `docs/superpowers/` liegen:

- [Konzept ai.TRI DATAmanager](docs/superpowers/specs/2026-12-09-dateimanager-design.md) – Gesamtkonzept mit den geplanten Zwischenständen
- [Konzept Belegeingang](docs/superpowers/specs/2026-12-10-belegeingang-design.md) – vom Scanner ins Archiv: Prüfung, Texterkennung, Benennung und Ablage mit KI
- [Bauplan Stand 1](docs/superpowers/plans/2026-12-09-aitri-stand-1.md)

Geplant sind drei Bereiche: **Dateien** (der Commander), **Prüfen** und **Sichern**. Prüfen und Sichern übernehmen die Funktionen des bisherigen [CSS ArchiveManager](https://github.com/KBR-Wothan/CSS-ArchiveManager), der danach in ai.TRI aufgeht.

## Technik

Windows 10/11 zuerst, so gebaut, dass eine spätere macOS-Fassung einfach möglich ist: .NET 10, Avalonia, portabler Ordner ohne Installation, Deutsch und Englisch.

## Lizenz

MIT – siehe [LICENSE](LICENSE).
