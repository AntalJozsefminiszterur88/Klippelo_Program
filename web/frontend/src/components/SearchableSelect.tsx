import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react'
import { createPortal } from 'react-dom'

export interface SearchableOption {
  id: number
  label: string
}

interface SearchableSelectProps {
  options: SearchableOption[]
  value: number | ''
  placeholder: string
  clearLabel: string
  ariaLabel: string
  onChange: (value: number | '') => void
}

interface ListPosition {
  left: number
  width: number
  top: number | null
  bottom: number | null
  maxHeight: number
}

/** A lista helye a képernyőn: a mező alatt, vagy fölötte, ha alul nincs elég hely. */
function measure(root: HTMLElement): ListPosition {
  const rect = root.getBoundingClientRect()
  const below = window.innerHeight - rect.bottom - 12
  const above = rect.top - 12
  const up = below < 220 && above > below
  return {
    left: rect.left,
    width: rect.width,
    top: up ? null : rect.bottom + 6,
    bottom: up ? window.innerHeight - rect.top + 6 : null,
    maxHeight: Math.max(120, Math.min(300, up ? above : below)),
  }
}

/** Kisbetűs, ékezet nélküli alak: a "gergo" megtalálja a "Gergő"-t is. */
function fold(text: string): string {
  return text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase()
}

/** Keresőmezős legördülő lista: gépelésre szűr, nyilakkal és Enterrel is kezelhető. */
export function SearchableSelect({ options, value, placeholder, clearLabel, ariaLabel, onChange }: SearchableSelectProps) {
  const listId = useId()
  const rootRef = useRef<HTMLDivElement | null>(null)
  const inputRef = useRef<HTMLInputElement | null>(null)
  const listRef = useRef<HTMLUListElement | null>(null)
  const [open, setOpen] = useState(false)
  const [position, setPosition] = useState<ListPosition | null>(null)
  const [query, setQuery] = useState('')
  const [activeIndex, setActiveIndex] = useState(0)

  const selected = options.find((option) => option.id === value)
  const sorted = useMemo(
    () => [...options].sort((a, b) => a.label.localeCompare(b.label, 'hu', { sensitivity: 'base', numeric: true })),
    [options],
  )

  const needle = fold(query.trim())
  const rows = useMemo<Array<SearchableOption | null>>(() => {
    if (!needle) return value === '' ? sorted : [null, ...sorted]
    // Előre azok, amelyek a keresett szöveggel kezdődnek, utána a többi találat.
    const starts = sorted.filter((option) => fold(option.label).startsWith(needle))
    const contains = sorted.filter((option) => !fold(option.label).startsWith(needle) && fold(option.label).includes(needle))
    return [...starts, ...contains]
  }, [needle, sorted, value])
  const active = Math.min(activeIndex, Math.max(0, rows.length - 1))

  function openList() {
    if (rootRef.current) setPosition(measure(rootRef.current))
    setQuery('')
    setActiveIndex(value === '' ? 0 : Math.max(0, sorted.findIndex((option) => option.id === value) + 1))
    setOpen(true)
  }

  function closeList() {
    setOpen(false)
    setQuery('')
  }

  function pick(row: SearchableOption | null) {
    onChange(row ? row.id : '')
    closeList()
    inputRef.current?.blur()
  }

  useEffect(() => {
    if (!open) return
    function handlePointerDown(event: PointerEvent) {
      const target = event.target as Node
      if (!rootRef.current?.contains(target) && !listRef.current?.contains(target)) {
        setOpen(false)
        setQuery('')
      }
    }
    // A lista a <body>-ban, rögzített helyen van (különben a kártya széle levágná),
    // ezért görgetéskor és átméretezéskor a mező után kell igazítani.
    function handleReposition(event: Event) {
      if (event.target instanceof Node && listRef.current?.contains(event.target)) return
      if (rootRef.current) setPosition(measure(rootRef.current))
    }
    document.addEventListener('pointerdown', handlePointerDown)
    window.addEventListener('scroll', handleReposition, true)
    window.addEventListener('resize', handleReposition)
    return () => {
      document.removeEventListener('pointerdown', handlePointerDown)
      window.removeEventListener('scroll', handleReposition, true)
      window.removeEventListener('resize', handleReposition)
    }
  }, [open])

  useEffect(() => {
    if (!open) return
    const list = listRef.current
    const item = list?.children[active] as HTMLElement | undefined
    if (!list || !item) return
    if (item.offsetTop < list.scrollTop) {
      list.scrollTop = item.offsetTop
    } else if (item.offsetTop + item.offsetHeight > list.scrollTop + list.clientHeight) {
      list.scrollTop = item.offsetTop + item.offsetHeight - list.clientHeight
    }
  }, [open, active, rows])

  function handleKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      if (!open) {
        openList()
        return
      }
      const step = event.key === 'ArrowDown' ? 1 : -1
      setActiveIndex(Math.min(Math.max(0, rows.length - 1), Math.max(0, active + step)))
    } else if (event.key === 'Enter') {
      if (!open) return
      event.preventDefault()
      if (rows.length > 0) pick(rows[active])
    } else if (event.key === 'Escape') {
      if (!open) return
      event.preventDefault()
      closeList()
      inputRef.current?.blur()
    } else if (event.key === 'Tab') {
      closeList()
    }
  }

  return (
    <div ref={rootRef} className={`searchable-select${open ? ' is-open' : ''}`}>
      <input
        ref={inputRef}
        type="text"
        role="combobox"
        aria-label={ariaLabel}
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        autoComplete="off"
        spellCheck={false}
        value={open ? query : selected?.label ?? ''}
        placeholder={open ? (selected ? `${selected.label} – írj a kereséshez` : 'Írj a kereséshez…') : placeholder}
        onFocus={() => { if (!open) openList() }}
        onClick={() => { if (!open) openList() }}
        onChange={(event) => {
          setQuery(event.target.value)
          setActiveIndex(0)
          if (!open) {
            if (rootRef.current) setPosition(measure(rootRef.current))
            setOpen(true)
          }
        }}
        onKeyDown={handleKeyDown}
      />
      {open && position ? createPortal(
        <ul
          ref={listRef}
          id={listId}
          role="listbox"
          className="searchable-list"
          style={{
            left: position.left,
            width: position.width,
            top: position.top ?? undefined,
            bottom: position.bottom ?? undefined,
            maxHeight: position.maxHeight,
          }}
        >
          {rows.length === 0 ? <li className="searchable-empty">Nincs találat</li> : rows.map((row, index) => (
            <li
              key={row ? row.id : 'clear'}
              role="option"
              aria-selected={row ? row.id === value : value === ''}
              className={`searchable-option${index === active ? ' is-active' : ''}${row && row.id === value ? ' is-selected' : ''}${row ? '' : ' is-clear'}`}
              onMouseDown={(event) => event.preventDefault()}
              onMouseEnter={() => setActiveIndex(index)}
              onClick={() => pick(row)}
            >
              {row ? row.label : clearLabel}
            </li>
          ))}
        </ul>,
        document.body,
      ) : null}
    </div>
  )
}
