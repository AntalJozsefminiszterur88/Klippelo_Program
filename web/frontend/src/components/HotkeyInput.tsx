import { useRef, useState, type KeyboardEvent } from 'react'
import { formatHotkey, modifierKeyCodes } from '../lib/hotkeys'

interface HotkeyInputProps {
  value: string
  onChange: (value: string) => void
  disabled?: boolean
}

/**
 * Gyorsbillentyű-rögzítő: kattintás után a következő lenyomott billentyűt
 * (a módosítókkal együtt) veszi fel. Esc = mégse, Backspace/Delete = törlés.
 */
export function HotkeyInput({ value, onChange, disabled }: HotkeyInputProps) {
  const [listening, setListening] = useState(false)
  const suppressKeyUpRef = useRef(false)

  function handleKeyDown(event: KeyboardEvent<HTMLButtonElement>) {
    if (!listening) {
      return
    }

    event.preventDefault()
    event.stopPropagation()
    suppressKeyUpRef.current = true

    if (!event.code || modifierKeyCodes.has(event.code)) {
      return // a módosító önmagában még nem gyorsbillentyű
    }

    const plain = !event.ctrlKey && !event.shiftKey && !event.altKey && !event.metaKey
    if (plain && event.code === 'Escape') {
      setListening(false)
      return
    }

    if (plain && (event.code === 'Backspace' || event.code === 'Delete')) {
      onChange('')
      setListening(false)
      return
    }

    const parts: string[] = []
    if (event.ctrlKey) parts.push('Ctrl')
    if (event.shiftKey) parts.push('Shift')
    if (event.altKey) parts.push('Alt')
    if (event.metaKey) parts.push('Meta')
    parts.push(event.code)
    onChange(parts.join('+'))
    setListening(false)
  }

  return (
    <div className="hotkey-input">
      <button
        type="button"
        className={`hotkey-button${listening ? ' is-listening' : ''}`}
        disabled={disabled}
        onClick={() => setListening((current) => !current)}
        onKeyDown={handleKeyDown}
        onKeyUp={(event) => {
          // A most felvett szóköz felengedése különben újra "kattintana" a gombon.
          if (suppressKeyUpRef.current) {
            suppressKeyUpRef.current = false
            event.preventDefault()
          }
        }}
        onBlur={() => setListening(false)}
      >
        {listening ? 'Nyomd le a billentyűt…' : formatHotkey(value)}
      </button>
      {value && !listening ? (
        <button type="button" className="secondary-button" disabled={disabled} onClick={() => onChange('')}>
          Törlés
        </button>
      ) : null}
    </div>
  )
}
