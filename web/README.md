# Klippelő Program (Web)

A webes verzió külön workspace-ben épül, hogy a desktop Avalonia app változatlan maradjon.

## Felépítés

- `backend/src/Klipper.Web.Api`: helyi ASP.NET Core host és API
- `frontend`: React + TypeScript + Vite UI
- `docs/architecture.md`: architektúra és tervezési döntések

## Fejlesztés

1. Backend:
   - `dotnet run --project web/backend/src/Klipper.Web.Api`
2. Frontend függőségek:
   - `cd web/frontend && npm install`
3. Frontend dev szerver:
   - `npm run dev`

## Build

1. `cd web/frontend && npm run build`
2. `dotnet run --project web/backend/src/Klipper.Web.Api`

A frontend build a backend `wwwroot` mappájába kerül, így a backend egyetlen lokális szerverként tudja kiszolgálni a GUI-t.

## Böngészős előnézet és hangszinkron

Az MP4/M4V/MOV fájlok első Opus hangsávját az előnézet AAC-ra alakítja,
miközben a videót újrakódolás nélkül másolja. Az eredeti felvétel, a vágás
és az export továbbra is az eredeti fájlt használja. Az AAC hangú és néma
felvételek közvetlenül játszódnak le.

Az előnézet első megnyitása rövid előkészítést igényel. Az eredmény a Klipper
adatkönyvtárának `previews-v1` mappájába kerül, fájlverziónként külön kulccsal.
A lejátszó kész MP4-ből, HTTP byte range kérésekkel tekerhet. 2 GiB felett a
gyorsítótár a 30 percnél régebbi előnézeteket törli; a friss fájlok miatt ez
a keret átmenetileg túlléphető.

Ellenőrzés: egy OBS H.264/Opus MP4 felvételt elkülönített Opera-példányban
lejátszva, majd 7,123 / 2,777 / 10,222 másodpercre tekerve az eredeti hang
kb. 1 másodperccel maradt le. Az előnézet mindhárom ponton megőrizte a
kezdettől mért szinkront (a Web Audio mintavételi késése kb. 19 ms volt).
Az automatikus `ClipPreviewServiceTests` a hangimpulzus időzítését tekerés
után, az eredeti fájl és a videócsomagok változatlanságát, a párhuzamos
kéréseket, a verzióváltást és a kompatibilis fájlok közvetlen lejátszását is ellenőrzi.

## Gyors indítás

- `cd web && ./start.sh`

Az indító script:

- telepíti a frontend csomagokat, ha még hiányoznak
- újrabuildeli a frontendet, ha a forrás frissebb a `wwwroot`-nál
- elindítja a helyi backend hostot
- alapból megnyitja a böngészőt
- ha a default port foglalt, megpróbál szabad portot találni
- ha a Klippelő Program már fut, nem indít második példányt, csak visszanyitja

Opciók:

- `./start.sh --rebuild`: frontend újrabuild kényszerítése
- `./start.sh --no-browser`: host indul, de nem nyit böngészőt

Környezeti változók:

- `KLIPPER_WEB_PORT=5195 ./start.sh`
- `KLIPPER_WEB_HOST=127.0.0.1 ./start.sh`
