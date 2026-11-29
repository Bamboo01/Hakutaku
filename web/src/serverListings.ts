// The server browser as GET /api/admin/server-listings describes it: every
// listing, hidden ones too, with why a hidden one is hidden. Shared by the Game
// servers page, the Overview card and the Server keys page's count.
import { api } from './api'

export type ListingStatus = 'visible' | 'stale' | 'keyRevoked' | 'communityOff' | 'unverified'

export type Listing = {
  id: number
  address: string
  gamePort: number
  queryPort: number
  official: boolean
  serverKeyId: number | null
  serverKeyName: string | null
  name: string
  map: string
  mode: string
  version: string
  players: number
  maxPlayers: number
  hasPassword: boolean
  tags: string[]
  createdAt: string
  lastHeartbeatAt: string
  lastVerifiedAt: string
  status: ListingStatus
  pendingJoinTickets: number
}

export type BrowserView = {
  generatedAt: string
  settings: { verifyQueryPort: boolean; allowKeyless: boolean; allowPrivateAddresses: boolean }
  timings: {
    heartbeatSeconds: number
    listingTtlSeconds: number
    reverifyAfterSeconds: number
    verifiedTtlSeconds: number
    deleteAfterSeconds: number
  }
  joinTickets: { pending: number; anyOfficialServer: number }
  listings: Listing[]
}

export const loadBrowser = () => api.get<BrowserView>('/api/admin/server-listings')

// What the badge says, and the longer reason in its tooltip. The rules are the
// server's (ServerBrowserService.Visible); this only names them.
export const STATUS: Record<ListingStatus, { label: string; why: string }> = {
  visible: { label: 'In the list', why: 'Players see this server and can get a join ticket for it.' },
  stale: {
    label: 'No heartbeat',
    why: 'Not heard from in the last 90 seconds, so it is hidden and nobody owns it. It is deleted 10 minutes after its last heartbeat.',
  },
  keyRevoked: { label: 'Key revoked', why: "Its server key was revoked or has expired, which hides the key's servers at once." },
  communityOff: { label: 'Community off', why: 'ServerBrowser:AllowKeyless is off, so community servers are hidden.' },
  unverified: { label: 'Query port silent', why: "Its query port hasn't answered Hakutaku's ping in 25 minutes." },
}

// A listing still in the list whose regular recheck is failing: its last good
// ping is older than one recheck period plus a couple of heartbeats. It drops
// out of the list once the ping is `verifiedTtlSeconds` old.
export function pingFailing(l: Listing, v: BrowserView): boolean {
  if (l.status !== 'visible' || !v.settings.verifyQueryPort) return false
  const age = (Date.parse(v.generatedAt) - Date.parse(l.lastVerifiedAt)) / 1000
  return age > v.timings.reverifyAfterSeconds + 2 * v.timings.heartbeatSeconds
}

// When a failing listing drops out of the list.
export const hiddenAt = (l: Listing, v: BrowserView) => new Date(Date.parse(l.lastVerifiedAt) + v.timings.verifiedTtlSeconds * 1000)

// "12 s ago", "4 min ago": finer than playerData's `ago`, since heartbeats come every 30 seconds.
export function since(iso: string, now: string): string {
  const s = Math.max(0, Math.round((Date.parse(now) - Date.parse(iso)) / 1000))
  if (s < 60) return `${s} s ago`
  if (s < 3600) return `${Math.floor(s / 60)} min ago`
  if (s < 86400) return `${Math.floor(s / 3600)} h ago`
  return `${Math.floor(s / 86400)} d ago`
}

export const visibleOnly = (v: BrowserView) => v.listings.filter((l) => l.status === 'visible')
