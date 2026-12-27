import type { ClipItemDto, TagDto } from '../api/contracts'

// A Medal klipfájlok neve: "MedalTV" + a játék neve szóközök nélkül + 17 számjegyű
// időbélyeg (év, hónap, nap, óra, perc, másodperc, ezredmásodperc), pl.
// "MedalTVCounterStrike220261225005112383.mp4".
const medalFilePattern = /^MedalTV(.+?)(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})\d{3}$/

const romanNumerals: Record<string, string> = {
  ii: '2', iii: '3', iv: '4', v: '5', vi: '6', vii: '7', viii: '8', ix: '9', x: '10',
}

interface MedalFileName {
  game: string
  time: string
}

function stripExtension(fileName: string): string {
  const dot = fileName.lastIndexOf('.')
  return dot > 0 ? fileName.slice(0, dot) : fileName
}

/** "CounterStrike2" -> "Counter Strike 2", "EASportsFC24" -> "EA Sports FC 24". */
function splitJoinedWords(text: string): string {
  return text
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .replace(/([A-Z]+)([A-Z][a-z])/g, '$1 $2')
    .replace(/([A-Za-z])(\d)/g, '$1 $2')
    .replace(/(\d)([A-Za-z])/g, '$1 $2')
}

function parseMedalFileName(fileName: string): MedalFileName | null {
  const match = medalFilePattern.exec(stripExtension(fileName))
  if (!match) return null
  return { game: splitJoinedWords(match[1]), time: `${match[5]}:${match[6]}:${match[7]}` }
}

function folderSegments(clip: ClipItemDto): string[] {
  return clip.directoryRelativePath.split(/[\\/]+/).map((part) => part.trim()).filter((part) => part && part !== '.')
}

/**
 * A kártyán és a lejátszóban mutatott cím. Az elnevezett klipnél ez a saját név; a még
 * névtelen Medal klipnél a hosszú fájlnév helyett "Játék · óó:pp:mm".
 */
export function clipTitle(clip: ClipItemDto): string {
  if (clip.assignedName) return clip.displayName
  if (clip.displayName !== stripExtension(clip.fileName)) return clip.displayName

  const medal = parseMedalFileName(clip.fileName)
  if (!medal) return clip.displayName

  const folders = folderSegments(clip)
  const game = folders.length > 0 ? folders[folders.length - 1] : medal.game
  return `${game} · ${medal.time}`
}

/** Szavakra bontás összehasonlításhoz: ékezetek és írásjelek nélkül, római számok arabra. */
function gameWords(text: string): string[] {
  return splitJoinedWords(text.normalize('NFD').replace(/[\u0300-\u036f]/g, ''))
    .toLowerCase()
    .split(/[^a-z0-9]+/)
    .filter(Boolean)
    .map((word) => romanNumerals[word] ?? word)
}

/** "counter strike 2" -> "cs2", "grand theft auto 5" -> "gta5". */
function acronym(words: string[]): string {
  return words.map((word) => (/^\d+$/.test(word) ? word : word[0])).join('')
}

function containsSequence(haystack: string[], needle: string[]): boolean {
  if (needle.length === 0 || needle.length > haystack.length) return false
  for (let start = 0; start + needle.length <= haystack.length; start += 1) {
    if (needle.every((word, offset) => haystack[start + offset] === word)) return true
  }
  return false
}

/** 0 = nem egyezik; minél nagyobb, annál biztosabb, hogy a tag ezt a játékot jelenti. */
function matchScore(game: string[], tag: string[]): number {
  if (game.length === 0 || tag.length === 0) return 0

  const gameKey = game.join('')
  const tagKey = tag.join('')
  if (gameKey === tagKey) return 100
  if (game.length >= 2 && acronym(game) === tagKey) return 90
  if (tag.length >= 2 && acronym(tag) === gameKey) return 85

  // Részleges egyezés csak egész szavakra (pl. "Mount & Blade II: Bannerlord" ->
  // "Bannerlord"), és csak ha az egyező rész elég hosszú és nem csupa szám.
  const partial = (whole: string[], part: string[], base: number) => {
    const key = part.join('')
    if (key.length < 4 || /^\d+$/.test(key) || !containsSequence(whole, part)) return 0
    return base + Math.min(25, key.length)
  }
  return Math.max(partial(game, tag, 55), partial(tag, game, 45))
}

/**
 * Megkeresi a klip játékához tartozó taget. A játék neve a klip mappáiból (a Medal, az
 * OBS szortírozó és a beépített rögzítő is játékonkénti mappába tesz) és a Medal fájlnévből jön.
 */
export function detectGameTag(clip: ClipItemDto, subjectTags: TagDto[]): TagDto | null {
  const candidates = folderSegments(clip).reverse()
  const medal = parseMedalFileName(clip.fileName)
  if (medal) candidates.push(medal.game)

  let best: TagDto | null = null
  let bestScore = 0
  for (const candidate of candidates) {
    const game = gameWords(candidate)
    for (const tag of subjectTags) {
      const score = matchScore(game, gameWords(tag.name))
      if (score > bestScore || (score === bestScore && score > 0 && best && tag.usage_count > best.usage_count)) {
        best = tag
        bestScore = score
      }
    }
  }

  return bestScore >= 50 ? best : null
}
