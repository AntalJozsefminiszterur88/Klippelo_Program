#!/usr/bin/env bash
# Sourced by web/start.sh; paths and runtime options belong to the entry point.

# --- Böngészőablak megnyitása a megfelelő monitoron ------------------------
#
# Az xdg-open a MEGLÉVŐ böngészőablakba tesz egy fület, vagyis oda, ahol a
# böngésző éppen áll -- tipikusan a második monitorra. Ezért a Klipper saját
# ablakot kap (--new-window), amit utána az elsődleges monitorra teszünk.
# Így a felhasználó többi füle érintetlen marad: nem az ő ablakát rángatjuk át.

default_browser_command() {
  local entry
  entry="$(xdg-settings get default-web-browser 2>/dev/null || true)"
  entry="${entry%.desktop}"
  [[ -n "$entry" ]] && command -v "$entry" >/dev/null 2>&1 && { echo "$entry"; return 0; }
  return 1
}

# Melyik böngésző nyissa meg a Klippert.
#
# Szándékosan NEM az alapértelmezett böngésző (az itt az Opera): a Klipper saját
# ablakot kap, hogy a felhasználó többi füle érintetlen maradjon, és hogy az
# ablak bezárása egyértelműen a program bezárását jelentse.
#
# Kimért különbség az ablak elhelyezésében:
#   - Chromium-félék (Chrome, Chromium, Brave): a --window-position kapcsolót
#     futó példány mellett is betartják, az ablak eleve a jó monitoron nyílik;
#   - Opera: figyelmen kívül hagyja a kapcsolót, mindig a legutóbbi ablaka
#     monitorán nyit, ezért az ablakot utólag kell áttenni (lásd
#     place_on_primary_monitor_if_needed, ~200 ms).
#   - Firefox: szintén nincs ilyen kapcsolója, viszont megjegyzi az utolsó
#     ablaka helyét.
#
# Az Opera az első választás, mert a klippek lejátszása benne a legjobb: a
# Firefox Linuxon gyengén birkózik meg a klippek H.264 videójával. Az ablak
# rossz monitorra nyílása kisebb baj, mint az akadozó lejátszás.
# Felülbírálható: KLIPPER_WEB_BROWSER=google-chrome ./start.sh
resolve_browser_command() {
  if [[ -n "${KLIPPER_WEB_BROWSER:-}" ]]; then
    if command -v "$KLIPPER_WEB_BROWSER" >/dev/null 2>&1; then
      echo "$KLIPPER_WEB_BROWSER"
      return 0
    fi
    echo "A kért böngésző nem található: $KLIPPER_WEB_BROWSER" >&2
  fi

  local candidate
  for candidate in opera google-chrome google-chrome-stable chromium chromium-browser brave-browser firefox; do
    if command -v "$candidate" >/dev/null 2>&1; then
      echo "$candidate"
      return 0
    fi
  done

  default_browser_command
}

# Igaz, ha a böngésző érti a Chromium-féle ablakpozíció-kapcsolókat.
browser_supports_window_flags() {
  case "$(basename "$1")" in
    google-chrome|google-chrome-stable|chromium|chromium-browser|brave-browser|vivaldi-stable|microsoft-edge*) return 0 ;;
    *) return 1 ;;
  esac
}

browser_window_ids() {
  local browser="$1"
  xdotool search --onlyvisible --class "$browser" 2>/dev/null | sort
}

primary_monitor_box() {
  # xrandr --listmonitors: " 0: +*DP-0 1920/598x1080/336+0+0  DP-0"
  # A csillag jelöli az elsődlegest. A /mm értékeket kivágjuk: 1920x1080+0+0
  xrandr --listmonitors 2>/dev/null \
    | awk '/\*/ {print $3; exit}' \
    | sed -E 's#/[0-9]+##g'
}

# Az elsődleges monitor HASZNÁLHATÓ területe: "szélesség magasság x y".
# A monitor nyers magassága nem jó, mert a panelek elvesznek belőle -- az ekkorára
# méretezett ablakban a böngésző tartalma levágva jelenik meg.
primary_work_area() {
  local box rest width height x y wa wa_y wa_h

  box="$(primary_monitor_box)"
  [[ -z "$box" ]] && return 1

  width="${box%%x*}"; rest="${box#*x}"
  height="${rest%%+*}"; rest="${rest#*+}"
  x="${rest%%+*}"; y="${rest#*+}"
  [[ -z "$width" || -z "$height" || -z "$x" || -z "$y" ]] && return 1

  # _NET_WORKAREA: "0, 0, 3840, 1033, ..." -- az összes monitorra közös doboz,
  # ezért csak a függőleges részét vesszük át.
  wa="$(xprop -root _NET_WORKAREA 2>/dev/null | sed 's/.*= //')"
  wa_y="$(printf '%s' "$wa" | cut -d, -f2 | tr -d ' ')"
  wa_h="$(printf '%s' "$wa" | cut -d, -f4 | tr -d ' ')"

  if [[ "$wa_y" =~ ^[0-9]+$ && "$wa_h" =~ ^[0-9]+$ ]]; then
    (( wa_y > y )) && y="$wa_y"
    (( wa_h < height )) && height="$wa_h"
  fi

  printf '%s %s %s %s\n' "$width" "$height" "$x" "$y"
}

# Csak akkor mozgat, ha az ablak közepe tényleg nem az elsődleges monitoron van.
# Chrome-mal ez sosem fut le érdemben; Operával igen.
place_on_primary_monitor_if_needed() {
  local window="$1"
  local area width height x y geo win_x win_y win_w win_h center_x

  area="$(primary_work_area)" || return 0
  read -r width height x y <<<"$area"

  geo="$(xdotool getwindowgeometry --shell "$window" 2>/dev/null || true)"
  [[ -z "$geo" ]] && return 0
  win_x="$(printf '%s' "$geo" | sed -n 's/^X=//p')"
  win_w="$(printf '%s' "$geo" | sed -n 's/^WIDTH=//p')"
  [[ -z "$win_x" || -z "$win_w" ]] && return 0

  center_x=$(( win_x + win_w / 2 ))
  if (( center_x >= x && center_x < x + width )); then
    return 0
  fi

  place_on_primary_monitor "$window"
}

place_on_primary_monitor() {
  local window="$1"
  local box rest x y hex has_wmctrl=0

  command -v xdotool >/dev/null 2>&1 || return 0
  box="$(primary_monitor_box)"
  [[ -z "$box" ]] && return 0

  rest="${box#*+}"          # 1920x1080+0+0 -> 0+0
  x="${rest%%+*}"
  y="${rest#*+}"
  [[ -z "$x" || -z "$y" ]] && return 0

  # A wmctrl HEXA ablakazonosítót vár, az xdotool viszont decimálisat ad.
  # Decimálissal a wmctrl 0-val tér vissza, de nem csinál semmit.
  hex="$(printf '0x%08x' "$window" 2>/dev/null || true)"
  if [[ -n "$hex" ]] && command -v wmctrl >/dev/null 2>&1; then
    has_wmctrl=1
  fi

  # A maximalizált ablakot előbb vissza kell állítani, különben a mozgatás
  # egyszerűen nem történik meg.
  # A szünetek szándékosan rövidek: az ablak láthatóan ugrik át a másik
  # monitorra, tehát minden ezredmásodperc számít. 0,05 s-mal háromból három
  # próbán helyesen landolt (X=0, 1920x1033).
  if [[ $has_wmctrl -eq 1 ]]; then
    wmctrl -i -r "$hex" -b remove,maximized_vert,maximized_horz >/dev/null 2>&1 || true
    sleep 0.05
  fi

  xdotool windowmove "$window" "$x" "$y" >/dev/null 2>&1 || true

  # Szándékosan NEM méretezünk kézzel a monitor nyers méretére: az nagyobb, mint
  # a valódi munkaterület (a panelek miatt), és az így túlméretezett ablakban a
  # böngésző tartalma levágva jelenik meg. A maximalizálást a WM végzi, az tudja
  # a helyes méretet. Ha nincs wmctrl, marad az ablak saját mérete.
  if [[ $has_wmctrl -eq 1 ]]; then
    sleep 0.05
    wmctrl -i -r "$hex" -b add,maximized_vert,maximized_horz >/dev/null 2>&1 || true
  fi

  xdotool windowactivate "$window" >/dev/null 2>&1 || true
}

open_in_own_window() {
  local url="$1"
  local browser before after new_window area width height x y

  command -v xdotool >/dev/null 2>&1 || return 1
  browser="$(resolve_browser_command)" || return 1

  if area="$(primary_work_area)"; then
    read -r width height x y <<<"$area"
  fi

  before="$(browser_window_ids "$browser")"

  if [[ -n "${width:-}" ]] && browser_supports_window_flags "$browser"; then
    # Ez a jó eset: az ablak eleve az elsődleges monitoron, jó méretben nyílik,
    # nem kell utólag odarángatni.
    "$browser" --new-window \
      --window-position="$x,$y" \
      --window-size="$width,$height" \
      "$url" >/dev/null 2>&1 &
  else
    "$browser" --new-window "$url" >/dev/null 2>&1 &
  fi

  # Megvárjuk, melyik ablakazonosító jelent meg újként -- ez a miénk, függetlenül
  # attól, mi a lap címe és hány ablak volt eddig.
  for _ in $(seq 1 120); do
    sleep 0.05
    after="$(browser_window_ids "$browser")"
    new_window="$(comm -13 <(printf '%s\n' "$before") <(printf '%s\n' "$after") 2>/dev/null | head -n 1)"
    if [[ -n "$new_window" ]]; then
      # Biztonsági háló: ha a böngésző mégis máshova nyitotta (pl. Opera, ami a
      # kapcsolókat figyelmen kívül hagyja), áttesszük.
      place_on_primary_monitor_if_needed "$new_window"
      return 0
    fi
  done

  return 0
}

open_url() {
  local url="$1"

  if [[ "$NO_BROWSER" == "1" ]]; then
    return 0
  fi

  if open_in_own_window "$url"; then
    return 0
  fi

  if command -v xdg-open >/dev/null 2>&1; then
    xdg-open "$url" >/dev/null 2>&1 &
    return 0
  fi

  if command -v open >/dev/null 2>&1; then
    open "$url" >/dev/null 2>&1 &
    return 0
  fi

  if command -v cmd.exe >/dev/null 2>&1; then
    cmd.exe /c start "" "$url" >/dev/null 2>&1
  fi
}
