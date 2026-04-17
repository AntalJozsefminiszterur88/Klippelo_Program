# Klipper Web Architecture

## Cél

A desktop funkcionalitás megőrzése mellett a GUI böngészőben fusson, miközben a fájlrendszeres, `ffmpeg`-es és hálózati műveletek továbbra is helyben, C# backendből menjenek.

## Alapelvek

- `local-first`: a klipekhez és exporthoz szükséges műveletek a felhasználó gépén futnak
- `thin frontend`: a böngésző csak UI és lejátszó réteg, nem ér közvetlenül fájlrendszerhez
- `shared domain`: a meglévő `Klipper.Core` és `Klipper.Infrastructure` marad a funkcionális alap
- `separate workspace`: a webes verzió külön `web/` mappában él, nem bolygatja a desktop appot

## Topológia

### Backend

- ASP.NET Core minimal API
- új webes orchestration réteg: `ClipWorkspaceService`
- új esemény-monitor: `SourceRootChangeMonitor`
- meglévő shared szolgáltatások:
  - fájlrendszer szkennelés
  - annotáció storage
  - thumbnail generálás
  - export
  - hash ellenőrzés

### Frontend

- React + TypeScript + Vite
- szerver state kezelés query-réteggel
- HTML5 video a natív `mpv` helyett
- SSE-alapú automatikus refresh a fájlrendszer változásaira

## API boundary

- `GET /api/workspace`
- `PUT /api/workspace/settings`
- `PUT /api/workspace/annotations`
- `DELETE /api/workspace/annotations`
- `POST /api/workspace/export`
- `GET /api/media/clip`
- `GET /api/media/thumbnail`
- `GET /api/events/source-root`

## Biztonsági és stabilitási elvek

- a frontend csak relatív klip- és mappa-azonosítókat használ
- a backend validálja, hogy minden navigáció az OBS root alatt maradjon
- videó stream range request támogatással megy
- a watcher külön singleton szolgáltatásként él, nem UI komponensekben
- a desktopos appdata storage újrahasznosítható, így az annotációk és beállítások átvihetők

## Fejlesztési fázisok

1. Alap host és web UI shell
2. Böngészés, preview, annotáció
3. Export workflow
4. Eseményes frissítés, finomhangolás, tesztek
