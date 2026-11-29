<!-- Game servers page: the server browser as Hakutaku holds it. Every listing,
     the ones players can't see too, with why a hidden one is hidden (no heartbeat,
     its key revoked, community servers turned off, its query port silent), who
     owns it (a server key, or "community" for a listing token), and how many join
     tickets are waiting on it. Above the table are the browser's settings and the
     join tickets not yet used.

     Read only, and refreshed by hand rather than on a timer: every admin call
     pushes the session's idle expiry forward, so a timer would keep an
     unattended tab signed in forever. A row opens to show its details. Any
     signed-in admin; reads GET /api/admin/server-listings. -->
<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import AppAlert from '../components/AppAlert.vue'
import AppCard from '../components/AppCard.vue'
import { ApiError } from '../api'
import { when } from '../playerData'
import {
  type BrowserView,
  type Listing,
  STATUS,
  hiddenAt,
  loadBrowser,
  pingFailing,
  since,
  visibleOnly,
} from '../serverListings'

const view = ref<BrowserView | null>(null)
const loading = ref(true)
const error = ref('')

const search = ref('')
type Show = 'all' | 'visible' | 'hidden'
const show = ref<Show>('all')
type Kind = 'all' | 'official' | 'community'
const kind = ref<Kind>('all')

const openRow = ref<number | null>(null)
const toggle = (l: Listing) => (openRow.value = openRow.value === l.id ? null : l.id)

async function load() {
  error.value = ''
  loading.value = true
  try {
    view.value = await loadBrowser()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Could not load the game servers.'
  } finally {
    loading.value = false
  }
}

const all = computed(() => view.value?.listings ?? [])
const visible = computed(() => (view.value ? visibleOnly(view.value) : []))
const summary = computed(() => ({
  servers: visible.value.length,
  official: visible.value.filter((l) => l.official).length,
  community: visible.value.filter((l) => !l.official).length,
  players: visible.value.reduce((n, l) => n + l.players, 0),
  hidden: all.value.length - visible.value.length,
}))

const shown = computed(() => {
  const q = search.value.trim().toLowerCase()
  return all.value.filter((l) => {
    if (show.value === 'visible' && l.status !== 'visible') return false
    if (show.value === 'hidden' && l.status === 'visible') return false
    if (kind.value === 'official' && !l.official) return false
    if (kind.value === 'community' && l.official) return false
    if (!q) return true
    return [l.name, l.address, l.map, l.mode, l.version, l.serverKeyName ?? '', ...l.tags].some((s) => s.toLowerCase().includes(q))
  })
})

const ago = (iso: string) => (view.value ? since(iso, view.value.generatedAt) : '')
const updated = computed(() => (view.value ? new Date(view.value.generatedAt).toLocaleTimeString() : ''))
const owner = (l: Listing) => (l.official ? l.serverKeyName ?? `key #${l.serverKeyId}` : 'Community')
// An address with a colon in it is IPv6, which needs brackets before a port.
const endpoint = (address: string, port: number) => (address.includes(':') ? `[${address}]:${port}` : `${address}:${port}`)

onMounted(load)
</script>

<template>
  <h1>Server list</h1>

  <AppAlert v-if="error" :message="error" />

  <p v-if="loading && !view" class="dim">Loading…</p>

  <template v-if="view">
    <div class="facts">
      <div class="fact">
        <span class="big">{{ summary.servers }}</span>
        <span class="dim">in the list · {{ summary.official }} official, {{ summary.community }} community</span>
      </div>
      <div class="fact">
        <span class="big">{{ summary.players }}</span>
        <span class="dim">players on them</span>
      </div>
      <div class="fact">
        <span class="big">{{ view.joinTickets.pending }}</span>
        <span class="dim" title="Unexpired and not yet used. A ticket lasts two minutes and works once.">
          join tickets waiting<template v-if="view.joinTickets.anyOfficialServer">
            · {{ view.joinTickets.anyOfficialServer }} for any official server</template>
        </span>
      </div>
      <div class="fact">
        <span class="big">{{ summary.hidden }}</span>
        <span class="dim">hidden from players</span>
      </div>
    </div>

    <ul class="settings" aria-label="Server browser settings">
      <li :class="{ off: !view.settings.allowKeyless }" title="ServerBrowser:AllowKeyless. Community servers list themselves without a server key.">
        Community servers: <strong>{{ view.settings.allowKeyless ? 'allowed' : 'off' }}</strong>
      </li>
      <li :class="{ off: !view.settings.verifyQueryPort }" title="ServerBrowser:VerifyQueryPort. A new listing is shown only once its query port answers an HKQ ping.">
        Query port check: <strong>{{ view.settings.verifyQueryPort ? 'on' : 'off' }}</strong>
      </li>
      <li :class="{ off: view.settings.allowPrivateAddresses }" title="ServerBrowser:AllowPrivateAddresses. Meant for local testing only.">
        Private addresses: <strong>{{ view.settings.allowPrivateAddresses ? 'allowed' : 'refused' }}</strong>
      </li>
    </ul>

    <AppCard flush>
      <template #head>
        <input v-model="search" class="search" type="search" placeholder="Search name, address, map, key or tag" aria-label="Search servers" />
        <select v-model="show" aria-label="Which servers">
          <option value="all">All</option>
          <option value="visible">In the list</option>
          <option value="hidden">Hidden</option>
        </select>
        <select v-model="kind" aria-label="Official or community">
          <option value="all">Official and community</option>
          <option value="official">Official</option>
          <option value="community">Community</option>
        </select>
        <span class="spacer" />
        <span class="dim">Updated {{ updated }}</span>
        <button class="secondary small" :disabled="loading" @click="load">{{ loading ? 'Loading…' : 'Refresh' }}</button>
      </template>

      <table>
        <thead>
          <tr>
            <th>Server</th>
            <th>Address</th>
            <th>Owner</th>
            <th class="num">Players</th>
            <th>Version</th>
            <th>Status</th>
            <th>Heartbeat</th>
            <th class="num" title="Join tickets not yet used">Tickets</th>
          </tr>
        </thead>
        <tbody>
          <template v-for="l in shown" :key="l.id">
            <tr
              class="row"
              :class="{ off: l.status !== 'visible' }"
              tabindex="0"
              :aria-expanded="openRow === l.id"
              @click="toggle(l)"
              @keydown.enter="toggle(l)"
            >
              <td>
                <span class="name">{{ l.name }}</span>
                <span v-if="l.hasPassword" class="lock" title="Needs a password">🔒</span>
                <span class="sub dim">{{ [l.map, l.mode].filter(Boolean).join(' · ') || '—' }}</span>
              </td>
              <td class="mono">{{ endpoint(l.address, l.gamePort) }}</td>
              <td>
                <span class="chip" :class="l.official ? 'official' : ''">{{ l.official ? 'Official' : 'Community' }}</span>
                <span v-if="l.official" class="sub dim">{{ owner(l) }}</span>
              </td>
              <td class="num">{{ l.players }}/{{ l.maxPlayers }}</td>
              <td class="dim">{{ l.version || '—' }}</td>
              <td>
                <span class="badge" :class="l.status" :title="STATUS[l.status].why">{{ STATUS[l.status].label }}</span>
                <span v-if="pingFailing(l, view)" class="sub warn" :title="`Its recheck is failing. Hidden at ${hiddenAt(l, view).toLocaleTimeString()} unless it answers.`">
                  ping failing
                </span>
              </td>
              <td class="dim" :title="when(l.lastHeartbeatAt)">{{ ago(l.lastHeartbeatAt) }}</td>
              <td class="num" :class="{ dim: !l.pendingJoinTickets }">{{ l.pendingJoinTickets }}</td>
            </tr>
            <tr v-if="openRow === l.id" class="details">
              <td colspan="8">
                <p class="why">{{ STATUS[l.status].why }}</p>
                <dl>
                  <dt>Listing ID</dt><dd class="mono">{{ l.id }}</dd>
                  <dt>Query port (UDP)</dt><dd class="mono">{{ endpoint(l.address, l.queryPort) }}</dd>
                  <dt>Owner</dt><dd>{{ l.official ? `Server key "${owner(l)}"` : 'Whoever holds its listing token' }}</dd>
                  <dt>Listed since</dt><dd>{{ when(l.createdAt) }}</dd>
                  <dt>Last heartbeat</dt><dd>{{ when(l.lastHeartbeatAt) }} ({{ ago(l.lastHeartbeatAt) }})</dd>
                  <dt>Last good ping</dt>
                  <dd>
                    {{ view.settings.verifyQueryPort ? `${when(l.lastVerifiedAt)} (${ago(l.lastVerifiedAt)})` : 'Not checked: the query port check is off' }}
                  </dd>
                  <dt>Tags</dt>
                  <dd>
                    <span v-for="t in l.tags" :key="t" class="chip">{{ t }}</span>
                    <span v-if="!l.tags.length" class="dim">none</span>
                  </dd>
                </dl>
              </td>
            </tr>
          </template>
          <tr v-if="!shown.length">
            <td colspan="8" class="dim">
              {{ all.length ? 'No server matches.' : 'No game servers have sent a heartbeat in the last 10 minutes.' }}
            </td>
          </tr>
        </tbody>
      </table>
    </AppCard>

    <p class="note dim">
      A server sends a heartbeat every {{ view.timings.heartbeatSeconds }} s. It leaves the list after
      {{ view.timings.listingTtlSeconds }} s without one and is deleted after {{ view.timings.deleteAfterSeconds / 60 }} min.
      Removing a listing from here would do nothing for long: the server would list itself again on its next heartbeat,
      so to take an official server down, revoke its key.
    </p>
  </template>
</template>

<style scoped>
h1 { margin: 0 0 1.25rem; font-size: 1.5rem; font-weight: 600; }
.dim { color: var(--text-dim); font-size: 0.85rem; }
.spacer { flex: 1; }
.small { padding: 0.25rem 0.6rem; font-size: 0.8rem; }
.mono { font-family: var(--mono); font-size: 0.8rem; word-break: break-all; }
.num { text-align: right; font-variant-numeric: tabular-nums; }
.search { max-width: 300px; padding: 0.4rem 0.6rem; }
select {
  font: inherit;
  font-size: 0.85rem;
  padding: 0.35rem 0.5rem;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--bg);
  color: var(--text);
}

.facts { display: grid; grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); gap: 1rem; margin-bottom: 1rem; }
.fact {
  display: flex;
  flex-direction: column;
  gap: 0.2rem;
  padding: 0.85rem 1rem;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--bg);
}
.big { font-size: 1.8rem; font-weight: 600; line-height: 1.1; font-variant-numeric: tabular-nums; }

.settings { display: flex; flex-wrap: wrap; gap: 0.5rem; margin: 0 0 1.25rem; padding: 0; list-style: none; }
.settings li {
  padding: 0.25rem 0.7rem;
  border: 1px solid var(--border);
  border-radius: 999px;
  font-size: 0.82rem;
  background: var(--surface);
  cursor: help;
}
.settings li.off strong { color: var(--danger); }

.row { cursor: pointer; }
.row:hover td, .row:focus-visible td { background: var(--surface); }
.row:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
.row.off td:not(:nth-child(6)) { opacity: 0.6; }
.name { font-weight: 600; }
.lock { margin-left: 0.3rem; font-size: 0.8rem; }
.sub { display: block; margin-top: 0.15rem; font-size: 0.78rem; }
.warn { color: var(--danger); }

.chip {
  display: inline-block;
  margin-right: 0.3rem;
  padding: 0.1rem 0.5rem;
  border: 1px solid var(--border);
  border-radius: 999px;
  font-size: 0.78rem;
  background: var(--surface);
}
.chip.official { border-color: var(--accent); }

.badge {
  display: inline-block;
  padding: 0.1rem 0.55rem;
  border-radius: 999px;
  font-size: 0.78rem;
  font-weight: 600;
  white-space: nowrap;
  border: 1px solid var(--border);
  color: var(--danger);
  cursor: help;
}
.badge.visible { background: var(--matcha); border-color: var(--matcha); color: #14170f; }

.details td { background: var(--surface); }
.why { margin: 0 0 0.6rem; font-size: 0.85rem; }
dl { display: grid; grid-template-columns: max-content 1fr; gap: 0.3rem 1rem; margin: 0; font-size: 0.85rem; }
dt { color: var(--text-dim); }
dd { margin: 0; }

.note { margin: 1rem 0 0; font-size: 0.8rem; max-width: 70ch; }

@media (max-width: 900px) {
  th:nth-child(5), td:nth-child(5), th:nth-child(7), td:nth-child(7) { display: none; }
}
</style>
