# Klipper Web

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

## Gyors indítás

- `cd web && ./start.sh`

Az indító script:

- telepíti a frontend csomagokat, ha még hiányoznak
- újrabuildeli a frontendet, ha a forrás frissebb a `wwwroot`-nál
- elindítja a helyi backend hostot
- alapból megnyitja a böngészőt
- ha a default port foglalt, megpróbál szabad portot találni
- ha a Klipper Web már fut, nem indít második példányt, csak visszanyitja

Opciók:

- `./start.sh --rebuild`: frontend újrabuild kényszerítése
- `./start.sh --no-browser`: host indul, de nem nyit böngészőt

Környezeti változók:

- `KLIPPER_WEB_PORT=5195 ./start.sh`
- `KLIPPER_WEB_HOST=127.0.0.1 ./start.sh`
