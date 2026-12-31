import { mkdir, readdir, writeFile } from 'node:fs/promises'
import { dirname, join, resolve } from 'node:path'
import { loadEnv, type Plugin } from 'vite'
import { seattleToday } from '../src/recurrence.ts'
import { buildPages, type SeoEvent, type SeoLocation } from './pages.ts'

const SITE = 'https://leonsqueercalendar.com'

/** A published file, or null when it isn't there (a brand-new environment). Tries again when the network fails. */
async function read<T>(url: string): Promise<T | null> {
  for (let attempt = 1; ; attempt++) {
    try {
      const response = await fetch(url, { signal: AbortSignal.timeout(30_000) })
      if (response.status === 404) return null
      if (!response.ok) throw new Error(`it answered ${response.status}`)
      return (await response.json()) as T
    } catch (error) {
      // Stop the build: publishing without the pages would take them all off the site (and out of Google).
      if (attempt >= 4) throw new Error(`Couldn't read ${url} for the event pages: ${error}`, { cause: error })
      await new Promise((done) => setTimeout(done, attempt * 3000))
    }
  }
}

/**
 * Adds the pages for search engines (pages.ts) to the built site. Not in coming-soon mode, and not in a build without
 * VITE_PUBLIC_DATA_URL (a build on your own computer), where the site is just the calendar.
 */
export function seoPages(extraHtml: string): Plugin {
  let outDir = ''
  let env: Record<string, string> = {}
  return {
    name: 'seo-pages',
    apply: 'build',
    configResolved(config) {
      outDir = resolve(config.root, config.build.outDir)
      env = loadEnv(config.mode, config.root, 'VITE_')
    },
    async closeBundle(error?: Error) {
      if (error) return
      const dataUrl = (env.VITE_PUBLIC_DATA_URL ?? '').replace(/\/$/, '')
      if (!dataUrl || env.VITE_COMING_SOON === 'true') {
        console.log(`Event pages: skipped (${dataUrl ? 'coming-soon mode' : 'no VITE_PUBLIC_DATA_URL'}).`)
        return
      }
      const events = await read<SeoEvent[]>(`${dataUrl}/data/events.json`)
      const locations = await read<SeoLocation[]>(`${dataUrl}/data/locations.json`)
      if (!events || !locations) {
        console.warn('Event pages: skipped, the calendar has not been published yet.')
        return
      }
      const font = (await readdir(join(outDir, 'assets'))).find((name) => /^Neuromax.*\.woff2$/.test(name))
      const pages = buildPages({
        events,
        locations,
        site: SITE,
        dataUrl,
        today: seattleToday(),
        fontUrl: font && `/assets/${font}`,
        extraHtml,
      })
      for (const [path, content] of pages) {
        const file = join(outDir, path)
        await mkdir(dirname(file), { recursive: true })
        await writeFile(file, content)
      }
      console.log(`Event pages: ${pages.size - 1} pages and the sitemap, from ${events.length} events.`)
    },
  }
}
