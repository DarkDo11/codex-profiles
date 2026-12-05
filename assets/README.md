# Codex Profiles icon

Original project artwork: two overlapping profile cards and opposing arrows,
using the application's navy and mint palette. No OpenAI trademark is used.

- `codex-profiles.svg`: editable vector source.
- `codex-profiles.png`: transparent 1024 × 1024 export.
- `codex-profiles.ico`: Windows icon with 16, 20, 24, 32, 40, 48, 64, 128 and 256 px images.

The artwork was drawn programmatically, without an image-generation service.
Rebuild the vector and raster assets with Windows PowerShell:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\generate-icon.ps1
```

The icon is covered by the repository's MIT license.
