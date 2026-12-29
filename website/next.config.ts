import type { NextConfig } from 'next'

// Static export: the site is plain HTML/CSS/JS, served from Cloud Run (nginx) or any static host.
const config: NextConfig = {
  output: 'export',
  trailingSlash: true,
  images: { unoptimized: true },
  poweredByHeader: false,
  reactStrictMode: true,
}
export default config
