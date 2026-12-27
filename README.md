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

### Windows – lépésről lépésre (első indítás)

1. **Telepítsd a három előfeltételt.** Nyiss egy PowerShell ablakot (Start menü → „PowerShell”), és futtasd egyenként:
   ```powershell
   winget install Microsoft.DotNet.SDK.8
   ```
   ```powershell
   winget install OpenJS.NodeJS.LTS
   ```
   ```powershell
   winget install Gyan.FFmpeg
   ```
   A telepítők rendszergazdai engedélyt kérhetnek (UAC ablak) – ezt hagyd jóvá.
2. **Indítsd el a programot:** dupla kattintás a `web\start.bat` fájlra.
3. **Várd meg az első indítást.** Ilyenkor letölti a frontend csomagokat és lefordítja a programot; ez néhány percig tarthat. A következő indítások másodpercek alatt megvannak.
4. **A program megnyílik a böngészőben** a `http://127.0.0.1:5188` címen. Ha nem nyílna meg magától, írd be ezt a címet a böngészőbe.
5. **Első beállítás:** a Beállításokban válaszd ki a klippelő módot, és add meg a klipek mappáját.
6. **Leállítás:** zárd be a fekete indítóablakot (vagy nyomj benne `Ctrl+C`-t).

Ha valami nem megy:

| Üzenet | Teendő |
| --- | --- |
| `Hiányzó parancs: npm` vagy `dotnet` | Telepítsd az 1. lépés szerint, majd indítsd újra a `start.bat`-ot. Az indító magától észreveszi a frissen telepített programot; ha mégsem, jelentkezz ki és be (vagy indítsd újra a gépet). |
| `Hiányzik a .NET 8 SDK` | A gépen csak .NET futtatókörnyezet van, SDK nincs. Futtasd: `winget install Microsoft.DotNet.SDK.8`. |
| A vágás, az előnézet vagy az összefűzés hibát ad | Hiányzik az FFmpeg: `winget install Gyan.FFmpeg`, utána indítsd újra a programot. |
| A beépített rögzítő „hiányzó motor” állapotot mutat | Forrásból futtatva a natív motort külön le kell fordítani, lásd [`capture/README.md`](capture/README.md). A kiadott (Releases) csomagban készen benne van. |

## Tesztek futtatása

```bash
# C# tesztek
dotnet test tests/Klipper.Tests/Klipper.Tests.csproj

# OBS szortírozó Python tesztek
python3 -m unittest discover -s tests/Klipper.Tests -p 'test_*.py'
```
