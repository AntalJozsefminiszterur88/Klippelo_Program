# Klip összevonás

A lejátszó **Klip összevonás** gombja a **Vágás** bal oldalán kapcsolja be a
kijelölést. Ctrl+kattintás (Macen Cmd+kattintás) hozzáad vagy eltávolít egy
klipet; billentyűzettel a kártya aktiválása is használható. A kijelölés
lapozás és mappaváltás közben megmarad. Egyszerre 2–24 klip választható.

Az előnézet időrendet, megtartott részeket, kihagyott átfedést és átugrott
időbeli réseket mutat. Csak a **Klipek egyesítése** indít fájlműveletet.
Az eredmény az időrend szerinti első forrás mappájába kerül, és annak címét,
feltöltőjét és tárgycímkéjét örökli. A cím a létrehozás előtt módosítható.

Az OBS fájlnevében a mentés ideje a felvétel végét jelöli. Az átfedések
illesztése közös videócsomagok SHA-256 lenyomataival történik, a negatív
előfutási időbélyegek kizárásával. Ez kezeli a hosszabb klipbe teljesen
belefoglalt rövid felvételeket is. Újrakódolt vagy különbözően vágott
felvételeknél az átfedés nem mindig igazolható; ilyenkor a program hibát
jelez és megtartja az összes eredetit. Azonos képméret és hangsávszám
szükséges. Minden hangsáv megmarad, az eredmény H.264/AAC MP4.

Az eredmény időbélyege és beágyazott `creation_time` mezője a legkésőbbi
forrás felvételi ideje, ezért a könyvtári és exportált időrend helyes marad.
A kész videó teljes dekódolási és hosszellenőrzése után következik az
eredetik lomtárba helyezése. Lomtárhiba esetén a kész eredmény megmarad,
a helyén maradt forrásokról külön figyelmeztetés jelenik meg.

Az **Összevonás visszavonása** a legutóbbi egyesítést bontja vissza. Több
művelet fordított sorrendben vonható vissza. A futó backend memóriában
tartja az előzményt; az ideiglenes másolatokból byte-ra azonos forrásokat,
eredeti fájlneveket, módosítási időket, címeket és címkéket állít vissza.
Az összevont eredmény a rendszer lomtárába kerül. Az eredeti helyén
található eltérő tartalmú fájlt a visszavonás sosem írja felül.
Az alkalmazás újraindításakor az előzmény elvész; az oldal frissítése
önmagában nem törli. A program szabályos leálláskor törli a másolatokat.

Ellenőrzés: `dotnet test tests/Klipper.Tests/Klipper.Tests.csproj -m:1`,
valamint a frontend `npm run lint` és `npm run build` parancsai. A médiatesztek
kizárólag generált videókat és teszt-lomtárkezelőt használnak.
