# Third-Party Notices & Provenance

Catalog definitions in `catalog.json` reference registry key paths, policy names, and Appx package IDs cross-checked against official Windows documentation and the following MIT-licensed upstream projects:

1. **Win11Debloat**
   - Repository: https://github.com/Raphire/Win11Debloat
   - Commit: `3d8feefbbc672d55af4b84c8681a1996538e04e2`
   - License: MIT (`Copyright (c) 2022 Raphire`)
   - Referenced files: `Config/Apps.json`, `Regfiles/*.reg`

2. **Sophia Script for Windows**
   - Repository: https://github.com/farag2/Sophia-Script-for-Windows
   - Commit: `022fd0ae200fdf55c7cfff944db94c7c0b43f1f0`
   - License: MIT (`Copyright (c) 2014–2026 farag2 & Inestic`)
   - Referenced files: `src/Sophia_Script_for_Windows_11_Arm/Module/Sophia.psm1`

3. **Chris Titus Tech's Windows Utility (WinUtil)**
   - Repository: https://github.com/ChrisTitusTech/winutil
   - Commit: `70c23c80641d7370532af2f619b2842658600842`
   - License: MIT (`Copyright (c) 2022 CT Tech Group LLC`)
   - Referenced files: `config/tweaks.json`

All Jettison engine code (`src/Jettison.Core`, `src/Jettison.App`, `src/Jettison.Tests`, `debloat/WinDebloat.ps1`), profile schemas (`profiles.json`), snapshot/conflict-detection rollback logic, and VM test/benchmark harnesses (`tests/`) are original implementations written for this project.
