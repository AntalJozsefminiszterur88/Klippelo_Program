# Klippelő Program

Cross-platform (**Windows és Linux**) helyi webes klipkezelő, vágó, összefűző és feltöltő alkalmazás **OBS Studio** és **Medal.tv** támogatással.

Az aktív alkalmazás a [`web/`](web/README.md) mappában található (ASP.NET Core 8 backend + React/TypeScript/Vite frontend).

## Főbb funkciók

- **Windows & Linux támogatás:** natív indítók mindkét rendszerre ([`web/start.ps1`](web/start.ps1) / [`web/start.bat`](web/start.bat) és [`web/start.sh`](web/start.sh)), valamint GitHub Releases csomagok.
- **Három klippelő mód a Beállításokban:**
  - **Beépített rögzítő (új, kísérleti):** a program maga veszi fel a képernyőt és a hangot egy natív motorral ([`capture/`](capture/README.md)), OBS nélkül — visszajátszási puffer, 15/30 mp-es mentés gyorsbillentyűre, élő állapot a fejlécben, ugyanazzal a játékmappás szortírozóval.
  - **OBS Studio mód:** beépített cross-platform klipszortírozó (Steam + egyéni játékfelismerés Windows-on és Linux X11-en, opcionális háttérben futással), amely csak az OBS kimeneti mappáját igényli.
  - **Medal.tv mód:** közvetlen Medal klipmappa-kezelés, opcionális `clips.json` címimporttal és beágyazott `creation_time` megőrzéssel exportáláskor.
- **Hibrid GitHub frissítő:** a Beállításokon belül ellenőrizhető az új verzió; Release telepítés esetén letölti az új csomagot és újraindítja a programot, Git repóból futtatva pedig `git pull` + újrafordítás + újraindítás történik.
- **Klipvágás, összefűzés és feltöltés:** gyors FFmpeg alapú vágás, több klip időbeli összefűzése visszavonással, hash alapú duplikáció-ellenőrzés és téma-tag tanulás.

## Könyvtárszerkezet

| Mappa | Tartalom |
| --- | --- |
| [`web/`](web/README.md) | Aktív webes alkalmazás (API + UI + Linux/Windows indító scriptek) |
| `src/Klipper.Core`, `src/Klipper.Infrastructure` | Megosztott C# mag, FFmpeg feldolgozás, beépített OBS szortírozó, Medal metaadat-olvasó |
| [`capture/`](capture/README.md) | `klipper-capture`: a beépített rögzítő natív motorja (C++/FFmpeg, Windows + Linux) |
| [`setup/`](setup/README.md) | OBS sablonok, opcionális Lua szkript és önálló Linux szortírozó |
| `tests/Klipper.Tests` | C# (.NET) és Python (OBS sorter) tesztek |
| [`archive/`](archive/README.md) | Korábbi, már nem használt verziók (`medal-renamer-python`, `desktop-avalonia`) |

## Gyors indítás

### Előfeltételek (forrásból futtatáshoz)
- **.NET 8 SDK**
- **Node.js / npm** (a frontend buildeléséhez)
- **FFmpeg** és **FFprobe** a `PATH`-ban

### Linux
```bash
cd web
./start.sh
```

### Windows
Dupla kattintás a [`web/start.bat`](web/start.bat) fájlra, vagy PowerShellből:
```powershell
cd web
.\start.ps1
```

Mindkét indító automatikusan telepíti/buildeli a frontendet és a backendet, elindítja a helyi szervert (`http://127.0.0.1:5188`), és megnyitja a böngészőben.

## Tesztek futtatása

```bash
# C# tesztek
dotnet test tests/Klipper.Tests/Klipper.Tests.csproj

# OBS szortírozó Python tesztek
python3 -m unittest discover -s tests/Klipper.Tests -p 'test_*.py'
```
