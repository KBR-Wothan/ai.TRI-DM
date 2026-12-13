# legacy/

`ArchiveManager/` ist der CSS ArchiveManager (WinForms, Version 1.8.2) mit seiner vollständigen Git-Geschichte, übernommen am
2026-12-13 aus dem Repository `KBR-Wothan/CSS-ArchiveManager` (Stand `cb7f60d`) per `git filter-repo --to-subdirectory-filter`.
Der übernommene Stand ist Commit `ffd2ba9` („Version 1.8.2: Punkte vor Stufe 3“). Die alten Tags (v1.6.2, v1.8.0, v1.8.1) sind als
`archivemanager-v…` vorgesehen; sie lassen sich aus der Cloud-Sitzung nicht pushen und werden von Hand nachgetragen
(PowerShell im Repo-Ordner):

```
git tag archivemanager-v1.6.2 95b2bd0
git tag archivemanager-v1.8.0 b61dad8
git tag archivemanager-v1.8.1 54c1c6e
git tag archivemanager-v1.8.2 ffd2ba9
git push origin --tags
```

- **Wird nicht gebaut** und gehört nicht zu `ai.TRI.sln`. Er ist nur Quelle für die Umzugsschritte U1a–U5.
- **Nicht ändern.** Neue Arbeit geschieht in `src/` (Projekt `Aitri.Resilienz` ab U1a). Herkunft einer Zeile: `git log --follow`.
- Wird mit U6 gelöscht (Plan: `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md`).
