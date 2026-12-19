# Klippelő Program — Web Architektúra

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

## A munkatér szolgáltatásainak felelőssége

A `ClipWorkspaceService` az API vékony közvetítője. Az önálló feladatok külön
szolgáltatásokban találhatók:

- `WorkspaceQueryService`: beállítások, könyvtárnézet, lapozás és megjelenítési DTO-k.
- `ClipCatalog`: egy klip feloldása és a létező klipek annotációinak kiválasztása.
- `ClipEditingService`: nevek/címkék mentése, átnevezés, kuka és vágás.
- `ClipExportWorkflow`: az elnevezett klipek exportkérelmének összeállítása.
- `ClipMetadataSyncService`: a szerver metaadatainak szinkronizálása.
- `WorkspacePaths`: a munkatérhez tartozó útvonal- és fájlnévszabályok.

A `WorkspaceOperationCoordinator` közös zárolást ad az exporthoz, a vágáshoz,
a fájlműveletekhez és a beállításváltáshoz. Ütközés esetén az API 409-es választ ad.
A `ClientPresenceTracker` ettől külön csak az alkalmazás élettartamát kezeli.

Az annotációtároló a teljes beolvasás–módosítás–írás műveletet zárolja, nem csak
az utolsó fájlírást. A `MediaProcessRunner` közösen kezeli az FFmpeg/FFprobe
kimenetének kiolvasását, a korlátozott méretű hibanaplót és a folyamat leállítását.
A bélyegképek ideiglenes fájlba készülnek, egyszerre legfeljebb két dekóderrel.

Vágás után az eredeti felvételi dátum megmarad. Ettől független tartalomverzió
frissíti a lejátszót és a képcímeket, a korábbi hash és bélyegkép érvénytelenné válik.
Egyetlen klip eléréséhez nincs teljes könyvtárbejárás; a közvetlen feloldás a
szimbolikus linkeket is ellenőrzi, hogy a klip a forrásmappán belül maradjon.

## Frontend feladatok

Az `App.tsx` a képernyő összeállítását kezeli. A lekérdezések és mentések a
`useWorkspaceQueries` és `useWorkspaceOperations` hookokban vannak, a navigáció,
a helyi menü és a klipműveletek saját hookot kaptak. A lejátszó mellett a
`useVideoTrim` kezeli a vágás állapotát, a `ClipTrimEditor` pedig a szerkesztő
megjelenítését. A vágás megerősítése, folyamatjelzése és hibája a felületen látható;
siker után az új tartalomverzió automatikusan újratölti a videót.

## Stílusok, export és indítás

Az `index.css` rendezett importlista; a `styles/` könyvtár külön fájlokban
tartja az alap-, munkatér-, lejátszó-, vágó-, űrlap-, render-, könyvtár-,
beállítás-, reszponzív és visszajelzési stílusokat. Az importok sorrendje
megőrzi a korábbi felülírási szabályokat.

Az `FfmpegClipExportService` a teljes csomag vezérlője. A `SingleClipExporter`
kezeli az egyes klipek célnevét, a korábbi exportok újrafelhasználását és az
FFmpeg-hívást, a `BatchExportUploader` pedig a csomagfeltöltést, annak állapotát
és a siker utáni takarítást. A feltöltés továbbra is csak akkor indul, ha minden
új export elkészült.

A `web/start.sh` marad az asztali parancsikon belépési pontja. A `web/scripts/`
moduljai külön kezelik a naplózást, a buildellenőrzést, a szerverfolyamatot és
a böngészőablakot. Az indító a saját könyvtárához képest tölti be őket.

## Asztali mpv lejátszó

Az Avalonia változatban a `MpvVideoPreviewController` a felületet, a
lejátszási listát és az állapotváltozásokat kapcsolja össze. Az alacsonyabb
szintű feladatok külön típusokba kerültek:

- `MpvPlayerSession`: a folyamat és az ideiglenes fájlok élettartama.
- `MpvCommandConnection`: parancsok és a kérésazonosítóhoz tartozó JSON-válaszok.
- `MpvPlaybackObserver`: lejátszási tulajdonságok figyelése külön kapcsolaton.
- `MpvIpcTransport`: Unix socket vagy Windows named pipe kapcsolat.
- `MpvLaunchOptions`: platform, futtatható fájl, argumentumok és billentyűk.
- `MpvValueReader`: a kapott JSON-értékek és fájlútvonalak kezelése.

A tesztek ablak nélküli mpv-folyamattal ellenőrzik a valódi válaszokat, a
hibás parancsot, az állapotfigyelést és a kapcsolódás megszakítását. Az mpv
`error`, `data` és `request_id` JSON-mezői explicit mezőnevekkel vannak leképezve.
