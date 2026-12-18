# Klipper Pro

Helyi webes klipkezelő, vágó, összefűző és feltöltő alkalmazás OBS Studio integrációval.

Az aktív alkalmazás a [`web/`](web/README.md) mappában található (ASP.NET Core 8 backend + React/TypeScript/Vite frontend).

## Könyvtárszerkezet

| Mappa | Tartalom |
| --- | --- |
| [`web/`](web/README.md) | Aktív webes alkalmazás (API + UI + indító scriptek) |
| `src/Klipper.Core`, `src/Klipper.Infrastructure` | Megosztott C# mag, FFmpeg feldolgozás, beállítások és feltöltési logika |
| [`setup/`](setup/README.md) | OBS Studio összekötés, automatikus klipszortírozó (`klipper_obs_sorter`), systemd service és asztali indítók |
| `tests/Klipper.Tests` | C# (.NET) és Python (OBS sorter) tesztek |
| [`archive/`](archive/README.md) | Korábbi, már nem használt verziók (`medal-renamer-python`, `desktop-avalonia`) |

## Gyors indítás

### Előfeltételek
- **.NET 8 SDK**
- **Node.js / npm** (a frontend buildeléséhez)
- **FFmpeg** és **FFprobe** a `PATH`-ban

### Linux
```bash
cd web
./start.sh
```
A script szükség esetén telepíti a frontend csomagokat, újrabuildeli a frontendet és a backendet, elindítja a lokális szervert (`http://127.0.0.1:5188`), és megnyitja a böngészőben.

### Windows / kézi indítás
```powershell
cd web/frontend
npm install
npm run build
cd ../..
dotnet run --project web/backend/src/Klipper.Web.Api
```

## Tesztek futtatása

```bash
# C# tesztek
dotnet test tests/Klipper.Tests/Klipper.Tests.csproj

# OBS szortírozó Python tesztek
python3 -m unittest discover -s tests/Klipper.Tests -p 'test_*.py'
```
