/** A rögzítő motor a KeyboardEvent.code neveit érti; ezek a megjelenítendő nevek. */
const friendlyKeyNames: Record<string, string> = {
  PageUp: 'Page Up',
  PageDown: 'Page Down',
  ArrowUp: '↑',
  ArrowDown: '↓',
  ArrowLeft: '←',
  ArrowRight: '→',
  Backquote: '`',
  Minus: '-',
  Equal: '=',
  BracketLeft: '[',
  BracketRight: ']',
  Semicolon: ';',
  Quote: "'",
  Backslash: '\\',
  Comma: ',',
  Period: '.',
  Slash: '/',
  NumpadAdd: 'Num +',
  NumpadSubtract: 'Num -',
  NumpadMultiply: 'Num *',
  NumpadDivide: 'Num /',
  NumpadDecimal: 'Num .',
  NumpadEnter: 'Num Enter',
  PrintScreen: 'Print Screen',
  ScrollLock: 'Scroll Lock',
}

export const modifierKeyCodes = new Set([
  'ControlLeft', 'ControlRight', 'ShiftLeft', 'ShiftRight',
  'AltLeft', 'AltRight', 'MetaLeft', 'MetaRight', 'OSLeft', 'OSRight',
])

/** "Ctrl+Shift+KeyK" -> "Ctrl + Shift + K" */
export function formatHotkey(value: string): string {
  if (!value.trim()) {
    return 'Nincs beállítva'
  }

  return value
    .split('+')
    .map((part) => {
      const token = part.trim()
      if (friendlyKeyNames[token]) return friendlyKeyNames[token]
      if (/^Key[A-Z]$/.test(token)) return token.slice(3)
      if (/^Digit\d$/.test(token)) return token.slice(5)
      if (/^Numpad\d$/.test(token)) return `Num ${token.slice(6)}`
      return token
    })
    .join(' + ')
}
