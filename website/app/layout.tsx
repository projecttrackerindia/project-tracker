import type { Metadata, Viewport } from 'next'
import '@fontsource-variable/inter'
import '@fontsource-variable/inter-tight'
import './globals.css'
import { SITE, SITE_URL } from '@/lib/site'

export const metadata: Metadata = {
  metadataBase: new URL(SITE_URL),
  title: { default: `${SITE.name}: projects, timesheets and team chat for Indian teams`, template: `%s · ${SITE.name}` },
  description: SITE.description,
  openGraph: { type: 'website', siteName: SITE.name, title: SITE.tagline, description: SITE.description, images: ['/screens/home.webp'], locale: 'en_IN' },
  twitter: { card: 'summary_large_image', title: SITE.tagline, description: SITE.description, images: ['/screens/home.webp'] },
  icons: { icon: [{ url: '/favicon.svg', type: 'image/svg+xml' }, { url: '/icon-192.png', sizes: '192x192' }], apple: '/apple-touch-icon.png' },
  alternates: { canonical: '/' },
}
export const viewport: Viewport = { themeColor: '#111111', width: 'device-width', initialScale: 1 }

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return <html lang="en-IN"><body>{children}</body></html>
}
