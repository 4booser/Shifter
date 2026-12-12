/** @type {import('tailwindcss').Config} */
module.exports = {
  content: ['./src/**/*.{ts,tsx}'],
  presets: [require('nativewind/preset')],
  theme: {
    // The type scale from shared/tokens, in place of Tailwind's own, so a
    // class lands on the same step a StyleSheet does. tests/tokens.spec.ts
    // holds these to shared/tokens.
    fontSize: {
      micro: '10px',
      '2xs': '11px',
      xs: '12px',
      sm: '13px',
      md: '14px',
      base: '15px',
      lg: '16px',
      xl: '18px',
      '2xl': '20px',
      '3xl': '24px',
      '4xl': '30px',
      display: '48px',
    },
    extend: {
      // The palette from shared/tokens, as constants/theme.ts names it: the
      // CSS variables are declared in global.css for light and dark, and
      // classes read them — so `bg-element text-ink` follows the system
      // scheme by itself.
      colors: {
        ink: 'var(--ink)',
        muted: 'var(--muted)',
        canvas: 'var(--canvas)',
        element: 'var(--element)',
        chosen: 'var(--chosen)',
        line: 'var(--line)',
        accent: 'var(--accent)',
        'accent-ink': 'var(--accent-ink)',
        'accent-soft': 'var(--accent-soft)',
        good: 'var(--good)',
        danger: 'var(--danger)',
      },
    },
  },
  plugins: [],
};
