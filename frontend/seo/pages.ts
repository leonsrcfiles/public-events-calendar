// Plain pages for search engines and shared links, made from the published calendar when the site is built:
//   /events/<title>-<id>/   one per event, with schema.org Event data (what Google's event listings are made from)
//   /events/                the next 30 days, with links to every kind of event and venue
//   /this-weekend/          Friday to Sunday
//   /categories/<name>/, /venues/<name>/
//   /sitemap.xml            the list of all of them
// The calendar itself is one address showing everything, and search engines need an address per event.
// See plugin.ts for when these are made; .github/workflows/refresh-pages.yml remakes them every morning.
import {
  addDays,
  describeRecurrence,
  formatDay,
  occurrencesOf,
  weekdayOf,
  type Occurrence,
} from '../src/recurrence.ts'

export type SeoEvent = {
  id: string
  title: string
  description: string
  location: string
  category: string
  categories?: string[]
  image: string
  link: string
  start: string
  end: string | null
  timeUnknown?: boolean
  recurrence: string
  excludedDates: string[]
}
export type SeoLocation = { name: string; address: string; url: string; neighborhood?: string; about?: string }

type Input = {
  events: SeoEvent[]
  locations: SeoLocation[]
  /** The site's address, without a slash at the end. */
  site: string
  /** Where images/<name> are published, without a slash at the end. */
  dataUrl: string
  /** Today in Seattle, YYYY-MM-DD. */
  today: string
  /** The site font's address, and anything else to put on every page (the visit counter). */
  fontUrl?: string
  extraHtml?: string
}

const SITE_NAME = 'Leons Queer Calendar'
/** How far ahead the lists look. */
const LIST_DAYS = 30
const PLACE_DAYS = 90
/** An event's page stays this long after it's over, so links to it don't break at once. */
const KEEP_DAYS = 30

type Dated = { event: SeoEvent; at: Occurrence }

// ---- Text ----

const escapeHtml = (text: string) =>
  text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&#39;')

/** Plain text as paragraphs, one per line. */
const paragraphs = (text: string) =>
  text
    .split(/\n+/)
    .map((p) => p.trim())
    .filter(Boolean)
    .map((p) => `<p>${escapeHtml(p)}</p>`)
    .join('\n')

const oneLine = (text: string) => text.replace(/\s+/g, ' ').trim()

function shorten(text: string, max: number) {
  const line = oneLine(text)
  if (line.length <= max) return line
  const cut = line.lastIndexOf(' ', max - 1)
  return line.slice(0, cut > max / 2 ? cut : max - 1).replace(/[\s,.;:–-]+$/, '') + '…'
}

export const slugOf = (text: string) =>
  text
    .normalize('NFKD')
    .replace(/[\u0300-\u036f'’]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .slice(0, 60)
    .replace(/^-+|-+$/g, '')

export const eventPath = (event: SeoEvent) =>
  `/events/${[slugOf(event.title), slugOf(event.id).slice(0, 8)].filter(Boolean).join('-')}/`

const isWebUrl = (url: string) => /^https?:\/\//i.test(url)
const sameName = (a: string, b: string) => oneLine(a).toLowerCase() === oneLine(b).toLowerCase()
/** "DRAG" → "Drag" (categories are stored in capitals). */
const capitalized = (name: string) => name.charAt(0).toUpperCase() + name.slice(1).toLowerCase()

const categoriesOf = (e: SeoEvent) =>
  [...new Set([e.category, ...(e.categories ?? [])].map((c) => c.trim().toUpperCase()))].filter(Boolean)

// ---- Dates (Seattle wall-clock) ----

function clock(start: string) {
  const [h, m] = start.slice(11, 16).split(':').map(Number)
  return `${h % 12 || 12}${m ? `:${String(m).padStart(2, '0')}` : ''} ${h < 12 ? 'AM' : 'PM'}`
}

const timeOf = (e: SeoEvent, at: Occurrence) =>
  e.timeUnknown ? (e.image ? 'See flyer for time' : 'Time TBA') : clock(at.start) + (at.end ? ` – ${clock(at.end)}` : '')

/** With Seattle's offset on that day, as search engines want it: 2027-01-23T21:00:00-08:00. */
export function withOffset(local: string) {
  const roughly = new Date(`${local.slice(0, 19)}-08:00`)
  const name = new Intl.DateTimeFormat('en-US', { timeZone: 'America/Los_Angeles', timeZoneName: 'longOffset' })
    .formatToParts(roughly)
    .find((p) => p.type === 'timeZoneName')!.value
  return local.slice(0, 19) + name.replace('GMT', '')
}

// ---- Pages ----

const CSS = (fontUrl?: string) => `
${fontUrl ? `@font-face{font-family:Neuromax;src:url('${fontUrl}') format('woff2');font-display:swap}` : ''}
*{box-sizing:border-box}
html{background:#000;color-scheme:dark}
body{margin:0;background:#000;color:#c9c7c2;font:16px/1.55 Neuromax,'Helvetica Neue',Arial,sans-serif}
a{color:inherit;text-underline-offset:3px}
a:focus-visible{outline:2px dashed #d2d2d2;outline-offset:3px}
header,main,footer{max-width:860px;margin:0 auto;padding:20px}
header{display:flex;flex-wrap:wrap;gap:10px 24px;align-items:center}
header a{text-decoration:none;text-transform:uppercase;letter-spacing:1.5px;font-size:13px}
header a:hover{text-decoration:underline}
header .brand{font-size:18px;color:#d2d2d2;margin-right:auto}
.bar{border-bottom:2px solid #d2d2d2}
h1{font-size:clamp(28px,6vw,44px);line-height:1.1;margin:24px 0 16px;color:#d2d2d2;font-weight:400;overflow-wrap:anywhere}
h2{font-size:20px;margin:36px 0 10px;color:#d2d2d2;font-weight:400}
.event{border:2px solid #d2d2d2;box-shadow:6px 6px 0 #ff2fa0,12px 12px 0 #00e5ff;padding:20px;margin:20px 12px 40px 0}
.event h1{margin-top:0}
.event img{display:block;max-width:100%;max-height:640px;margin:20px 0}
.muted{color:#a3a3a3}
dl{margin:0}dt{color:#a3a3a3;font-size:13px;text-transform:uppercase;letter-spacing:1px}dd{margin:0 0 14px}
ul{list-style:none;padding:0;margin:0}
.list li{border-top:1px solid #2c2c2c;padding:12px 0}
.list a{color:#d2d2d2;font-size:18px;overflow-wrap:anywhere}
.tags li{display:inline-block;margin:0 14px 8px 0}
.button{display:inline-block;background:#d2d2d2;color:#000;padding:10px 18px;text-decoration:none;margin:4px 10px 4px 0}
footer{border-top:1px solid #2c2c2c;color:#a3a3a3;font-size:14px;margin-top:40px}
`.trim()

export function buildPages(input: Input): Map<string, string> {
  const { events, locations, site, dataUrl, today } = input
  const pages = new Map<string, string>()
  const css = CSS(input.fontUrl)

  const placeOf = (name: string) => (name ? locations.find((l) => sameName(l.name, name)) : undefined)
  const venuePath = (name: string) => `/venues/${slugOf(name)}/`
  const categoryPath = (name: string) => `/categories/${slugOf(name)}/`

  function page(path: string, o: { title: string; description: string; body: string; image?: string; data?: object }) {
    const url = site + path
    const description = escapeHtml(shorten(o.description, 155))
    const title = escapeHtml(o.title)
    pages.set(
      path + 'index.html',
      `<!doctype html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${title} | ${SITE_NAME}</title>
<meta name="description" content="${description}">
<link rel="canonical" href="${url}">
<link rel="icon" type="image/svg+xml" href="/favicon.svg">
<meta property="og:type" content="website">
<meta property="og:site_name" content="${SITE_NAME}">
<meta property="og:title" content="${title}">
<meta property="og:description" content="${description}">
<meta property="og:url" content="${url}">
${o.image ? `<meta property="og:image" content="${escapeHtml(o.image)}">\n` : ''}<meta name="twitter:card" content="${o.image ? 'summary_large_image' : 'summary'}">
<style>${css}</style>
${o.data ? `<script type="application/ld+json">${JSON.stringify(o.data).replace(/</g, '\\u003c')}</script>\n` : ''}</head>
<body>
<div class="bar"><header>
<a class="brand" href="/">${SITE_NAME}</a>
<a href="/">Calendar</a>
<a href="/events/">All events</a>
<a href="/this-weekend/">This weekend</a>
</header></div>
<main>
${o.body}
</main>
<footer>Queer events in Seattle, WA. <a href="/">Open the calendar</a> · <a href="/#/contact">Contact</a></footer>
${input.extraHtml ?? ''}
</body>
</html>
`,
    )
  }

  const byStart = (a: Dated, b: Dated) => a.at.start.localeCompare(b.at.start) || a.event.title.localeCompare(b.event.title)
  const between = (list: SeoEvent[], from: string, to: string): Dated[] =>
    list.flatMap((event) => occurrencesOf(event, from, to).map((at) => ({ event, at }))).sort(byStart)

  const listItem = ({ event, at }: Dated) =>
    `<li><a href="${eventPath(event)}">${escapeHtml(event.title)}</a><br><span class="muted">${escapeHtml(
      [formatDay(at.date), timeOf(event, at), event.location].filter(Boolean).join(' · '),
    )}</span></li>`
  const list = (dated: Dated[]) =>
    dated.length ? `<ul class="list">\n${dated.map(listItem).join('\n')}\n</ul>` : '<p>Nothing on the calendar yet. Check back soon.</p>'

  // ---- One page per event ----
  const live: SeoEvent[] = []
  for (const event of events) {
    const coming = occurrencesOf(event, today, addDays(today, 400))
    const next = coming[0] ?? occurrencesOf(event, addDays(today, -KEEP_DAYS), today).at(-1)
    if (!next) continue
    const over = coming.length === 0
    if (!over) live.push(event)

    const place = placeOf(event.location)
    const image = event.image ? `${dataUrl}/images/${encodeURIComponent(event.image)}` : undefined
    const when = `${formatDay(next.date, true)}, ${timeOf(event, next)}`
    const where = event.location ? ` at ${event.location}` : ''
    const about = oneLine(event.description)
    const summary = `${formatDay(next.date, true)}${event.timeUnknown ? '' : `, ${clock(next.start)}`}${where}, Seattle. ${about}`
    const repeats = describeRecurrence(event.recurrence, event.start)

    const facts: [string, string][] = [['When', escapeHtml(when)]]
    if (repeats) facts.push(['Repeats', escapeHtml(repeats)])
    if (coming.length > 1) {
      facts.push(['Next dates', coming.slice(0, 6).map((o) => escapeHtml(formatDay(o.date))).join(' · ')])
    }
    if (event.location) {
      const name = place ? `<a href="${venuePath(place.name)}">${escapeHtml(place.name)}</a>` : escapeHtml(event.location)
      facts.push(['Where', [name, escapeHtml(place?.address ?? ''), escapeHtml(place?.neighborhood ?? '')].filter(Boolean).join('<br>')])
    }
    const kinds = categoriesOf(event)

    page(eventPath(event), {
      title: `${shorten(event.title, 70)} – ${formatDay(next.date, true)}${where}`,
      description: summary,
      image,
      // Search engines need a place for an event. The time is left out when it isn't known, not made up.
      data: event.location
        ? {
            '@context': 'https://schema.org',
            '@type': 'Event',
            name: event.title,
            url: site + eventPath(event),
            startDate: event.timeUnknown ? next.date : withOffset(next.start),
            ...(next.end && !event.timeUnknown ? { endDate: withOffset(next.end) } : {}),
            eventStatus: 'https://schema.org/EventScheduled',
            eventAttendanceMode: 'https://schema.org/OfflineEventAttendanceMode',
            location: {
              '@type': 'Place',
              name: place?.name ?? event.location,
              address: place?.address || { '@type': 'PostalAddress', addressLocality: 'Seattle', addressRegion: 'WA', addressCountry: 'US' },
            },
            ...(image ? { image: [image] } : {}),
            description: about ? shorten(about, 1000) : oneLine(`${event.title}${where}, Seattle.`),
          }
        : undefined,
      body: `<article class="event">
<h1>${escapeHtml(event.title)}</h1>
${over ? '<p><strong>This event is over.</strong> <a href="/events/">See what’s coming up</a>.</p>\n' : ''}<dl>${facts
        .map(([name, value]) => `<dt>${name}</dt><dd>${value}</dd>`)
        .join('')}</dl>
${image ? `<img src="${escapeHtml(image)}" alt="${escapeHtml(`Flyer for ${event.title}`)}">\n` : ''}${paragraphs(event.description)}
<p>${isWebUrl(event.link) ? `<a class="button" href="${escapeHtml(event.link)}" rel="noopener">More info</a>` : ''}<a class="button" href="/">Open the calendar</a></p>
${kinds.length ? `<ul class="tags">${kinds.map((c) => `<li><a href="${categoryPath(c)}">${escapeHtml(capitalized(c))}</a></li>`).join('')}</ul>` : ''}
</article>`,
    })
  }

  // ---- Lists ----
  const kinds = [...new Set(live.flatMap(categoriesOf))].filter(slugOf).sort()
  const venues = locations.filter((l) => slugOf(l.name) && live.some((e) => sameName(e.location, l.name)))

  // Every event's categories and venue link to their page, so past ones that no coming event uses get one too.
  const shownEvents = events.filter((e) => pages.has(eventPath(e) + 'index.html'))
  for (const kind of new Set(shownEvents.flatMap(categoriesOf))) {
    if (!slugOf(kind)) continue
    const name = capitalized(kind)
    page(categoryPath(kind), {
      title: `${name}: queer events in Seattle`,
      description: `Coming up on Seattle's queer calendar under ${name}: dates, times, places and flyers, updated daily.`,
      body: `<h1>${escapeHtml(name)}: queer events in Seattle</h1>\n${list(
        between(live.filter((e) => categoriesOf(e).includes(kind)), today, addDays(today, PLACE_DAYS)),
      )}`,
    })
  }
  for (const venue of locations.filter((l) => slugOf(l.name) && shownEvents.some((e) => sameName(e.location, l.name)))) {
    const area = venue.neighborhood ? ` in ${venue.neighborhood}` : ''
    page(venuePath(venue.name), {
      title: `${venue.name}: upcoming events${area}, Seattle`,
      description: `What's coming up at ${venue.name}${area}, Seattle${venue.address ? ` (${venue.address})` : ''}: dates, times and flyers, updated daily.`,
      body: `<h1>${escapeHtml(venue.name)}: upcoming events</h1>
<p>${escapeHtml([venue.address, venue.neighborhood].filter(Boolean).join(' · '))}${
        isWebUrl(venue.url) ? ` · <a href="${escapeHtml(venue.url)}" rel="noopener">Their page</a>` : ''
      }</p>
${paragraphs(venue.about ?? '')}
${list(between(live.filter((e) => sameName(e.location, venue.name)), today, addDays(today, PLACE_DAYS)))}`,
    })
  }

  // This weekend: from Friday (or today, once it has started) to Sunday.
  const weekday = weekdayOf(today)
  const friday = weekday === 0 || weekday >= 5 ? today : addDays(today, 5 - weekday)
  const sunday = addDays(friday, (7 - weekdayOf(friday)) % 7)
  page('/this-weekend/', {
    title: 'Queer events in Seattle this weekend',
    description: `Queer parties, drag, art and social nights in Seattle this weekend, ${formatDay(friday)} to ${formatDay(sunday)}: times, places and flyers.`,
    body: `<h1>Queer events in Seattle this weekend</h1>
<p>${escapeHtml(friday === sunday ? formatDay(friday, true) : `${formatDay(friday)} to ${formatDay(sunday, true)}`)}</p>
${list(between(live, friday, sunday))}`,
  })

  const links = (items: [string, string][]) =>
    `<ul class="tags">${items.map(([path, name]) => `<li><a href="${path}">${escapeHtml(name)}</a></li>`).join('')}</ul>`
  page('/events/', {
    title: 'Upcoming queer events in Seattle',
    description: 'Every queer event on the calendar in Seattle for the next 30 days: dance parties, drag, karaoke, markets, art, kink and more.',
    body: `<h1>Upcoming queer events in Seattle</h1>
<p>The next ${LIST_DAYS} days. <a href="/">Open the full calendar</a> to filter by kind and neighborhood.</p>
<h2>By kind</h2>
${links(kinds.map((k) => [categoryPath(k), capitalized(k)]))}
<h2>By venue</h2>
${links(venues.map((v) => [venuePath(v.name), v.name]))}
<h2>By date</h2>
${list(between(live, today, addDays(today, LIST_DAYS)))}`,
  })

  // Only what's still coming: pages kept for past events aren't worth a search engine's time.
  const urls = [
    '/',
    '/events/',
    '/this-weekend/',
    ...kinds.map(categoryPath),
    ...venues.map((v) => venuePath(v.name)),
    ...live.map(eventPath),
  ]
  pages.set(
    '/sitemap.xml',
    `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${[...new Set(urls)].map((path) => `  <url><loc>${site}${path}</loc></url>`).join('\n')}
</urlset>
`,
  )
  return pages
}
