# legacy/

`ArchiveManager/` ist der CSS ArchiveManager (WinForms, Version 1.8.2) mit seiner vollständigen Git-Geschichte, übernommen am
2026-12-13 aus dem Repository `KBR-Wothan/CSS-ArchiveManager` (Stand `cb7f60d`) per `git filter-repo --to-subdirectory-filter`.
Der übernommene Stand ist Commit `ffd2ba9` („Version 1.8.2: Punkte vor Stufe 3“). Die Tags heißen hier `archivemanager-v1.6.2`, `-v1.8.0`, `-v1.8.1` und `-v1.8.2` (= übernommener Stand).

- **Wird nicht gebaut** und gehört nicht zu `ai.TRI.sln`.
- Seit U1a liegen der oberflächenfreie Kern in `src/Aitri.Resilienz/` und die Tests in `tests/Aitri.Resilienz.Tests/` (per `git mv`).
  Hier bleiben nur die WinForms-Oberfläche, `Program.cs` (Kommandozeile), Doku und Werkzeuge – Vorlage für U1–U5.
- **Nicht ändern.** Neue Arbeit geschieht in `src/` (Projekt `Aitri.Resilienz` ab U1a). Herkunft einer Zeile: `git log --follow`.
- Wird mit U6 gelöscht (Plan: `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md`).

Seit U1 Teil 1 liegt der Selbsttest als xUnit-Charakterisierung in `tests/Aitri.Resilienz.Tests/SelfTestChecks.cs`.
