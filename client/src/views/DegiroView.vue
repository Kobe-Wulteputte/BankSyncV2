<script setup lang="ts">
import FileUpload, { type FileUploadUploaderEvent } from 'primevue/fileupload'
import Message from 'primevue/message'
import { onMounted, onUnmounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { importDegiro } from '@/api/banks'
import { ApiError, getToken } from '@/api/client'
import type { DegiroImportResult } from '@/api/types'
import { useLookupStore } from '@/stores/lookups'
import { ACK, bookmarkletHref, isDegiroMessage } from '@/utils/degiroBookmarklet'
import { formatMoney } from '@/utils/format'

const lookups = useLookupStore()
const href = bookmarkletHref(window.location.origin)

const busy = ref(false)
const result = ref<DegiroImportResult | null>(null)
const failure = ref('')
let received = false

async function run(csv: string) {
  busy.value = true
  result.value = null
  failure.value = ''
  try {
    result.value = await importDegiro(csv)
    void lookups.reloadAccounts()
  } catch (e) {
    // Also toasted, but that is gone by the time you switch from the Degiro tab.
    const details = e instanceof ApiError && e.errors ? Object.values(e.errors).flat().join(' ') : ''
    failure.value = details || (e instanceof Error ? e.message : String(e))
  } finally {
    busy.value = false
  }
}

async function upload(e: FileUploadUploaderEvent) {
  const file = Array.isArray(e.files) ? e.files[0] : e.files
  if (file) await run(await file.text())
}

// The bookmarklet resends until acknowledged; only the first copy is imported. Acknowledged after the login check,
// so when that leaves for the login page the bookmarklet is still sending on return.
async function onMessage(e: MessageEvent) {
  if (!isDegiroMessage(e)) return
  await getToken()
  ;(e.source as Window | null)?.postMessage({ type: ACK }, e.origin)
  if (received) return
  received = true
  void run(e.data.payload)
}

onMounted(() => window.addEventListener('message', onMessage))
onUnmounted(() => window.removeEventListener('message', onMessage))
</script>

<template>
  <h1 class="page-title">Degiro</h1>

  <Message v-if="busy" severity="info" :closable="false">Importing trades and fetching prices…</Message>
  <Message v-else-if="failure" severity="error" :closable="false">Import failed: {{ failure }}</Message>
  <Message v-else-if="result" :severity="result.value === null ? 'warn' : 'success'" :closable="false">
    {{ result.trades }} trades read, {{ result.new }} new.
    <template v-if="result.value === null">Prices could not be fetched; the next sync tries again.</template>
    <template v-else>Value now: {{ formatMoney(result.value) }}.</template>
    <RouterLink :to="{ name: 'net-worth' }">View net worth</RouterLink>
  </Message>

  <div class="card col gap-2 mt-3">
    <strong>Import with the bookmarklet</strong>
    <ol class="small steps">
      <li>
        Drag this link to your bookmarks bar (once):
        <a :href="href" class="bookmarklet" @click.prevent>BankSync Degiro</a>
      </li>
      <li>Open <a href="https://trader.degiro.nl" target="_blank" rel="noopener">trader.degiro.nl</a> and log in.</li>
      <li>Click the bookmark, then click <em>Send to BankSync</em> in the bar that appears.</li>
    </ol>
    <span class="muted small">Do this after you bought or sold something. Your Degiro login stays in that tab; only the list of trades is sent here. Prices update by themselves.</span>
  </div>

  <div class="card col gap-2 mt-3">
    <strong>Or upload the file</strong>
    <span class="muted small">Export <code>Transactions.csv</code> on Degiro's transactions page. Older trades that are not in the file are kept.</span>
    <div>
      <FileUpload mode="basic" custom-upload auto accept=".csv" choose-label="Choose Transactions.csv" :disabled="busy" @uploader="upload" />
    </div>
  </div>
</template>

<style scoped>
.steps { margin: 0; padding-left: 1.25rem; line-height: 1.8; }
.bookmarklet {
  display: inline-block; padding: .1rem .6rem; border-radius: var(--p-content-border-radius);
  background: var(--p-highlight-background); color: var(--p-highlight-color); cursor: grab;
}
</style>
