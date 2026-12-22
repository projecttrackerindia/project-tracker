import type { MetadataRoute } from 'next'
import { SITE_URL } from '@/lib/site'
export const dynamic = 'force-static'
export default function sitemap(): MetadataRoute.Sitemap {
  return ['', '/pricing/', '/security/'].map(p => ({ url: `${SITE_URL}${p || '/'}`, changeFrequency: 'monthly', priority: p ? 0.8 : 1 }))
}
