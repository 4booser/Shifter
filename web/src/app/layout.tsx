import type { Metadata, Viewport } from 'next';
import { Inter } from 'next/font/google';

import './globals.css';
import { Boot } from '@/components/layout/boot';
import { headScript } from '@/components/layout/head-script';

const inter = Inter({ subsets: ['latin', 'cyrillic'], variable: '--font-inter' });

export const metadata: Metadata = {
  title: 'Shifter',
  description: 'Смены, посчитанные как следует.',
  manifest: '/manifest.webmanifest',
  icons: { icon: '/favicon.ico', apple: '/icons/apple-touch-icon.png' },
};

export const viewport: Viewport = {
  themeColor: '#17181c',
};

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    // The theme, the language and the cover over the build's page are set
    // before paint by the script below; suppressHydrationWarning covers the
    // attributes it writes. The HTML says Russian because that is the
    // language the build draws the pages in (PRERENDER_LANGUAGE), and the
    // script corrects it for anybody who reads another.
    <html lang="ru" data-theme="system" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: headScript() }} />
        {/* Without a script nothing would ever reveal the blocks that wait
            for one; they are simply shown. */}
        <noscript>
          <style>{'.reveal{opacity:1}'}</style>
        </noscript>
      </head>
      <body className={inter.variable}>
        <Boot>{children}</Boot>
      </body>
    </html>
  );
}
