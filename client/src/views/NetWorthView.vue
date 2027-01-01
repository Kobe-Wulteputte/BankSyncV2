<script setup lang="ts">
import Button from 'primevue/button'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import Skeleton from 'primevue/skeleton'
import { computed, onMounted, ref } from 'vue'
import { getHoldings, getNetWorth } from '@/api/analytics'
import type { AssetKind, NetWorthAccount } from '@/api/types'
import { VChart, type EChartsOption } from '@/charts'
import BalancesDialog from '@/components/BalancesDialog.vue'
import ManualAccountDialog from '@/components/ManualAccountDialog.vue'
import StatTile from '@/components/StatTile.vue'
import { useAsync, useDark, useMobile } from '@/composables'
import { ASSET_KINDS } from '@/utils/assets'
import { formatDate, formatMoney, formatMoneyCompact, formatMonth } from '@/utils/format'

const dark = useDark()
const mobile = useMobile()

const { data, loading, error, run } = useAsync(getNetWorth)
const { data: holdings, run: loadHoldings } = useAsync(getHoldings)
onMounted(() => {
  void run()
  void loadHoldings()
})
// Skeletons only on the first load: after an edit the page keeps its numbers until the new ones arrive.
const firstLoad = computed(() => loading.value && !data.value)

const addAccount = ref(false)
const balancesOpen = ref(false)
const selected = ref<NetWorthAccount | null>(null)
function openBalances(a: NetWorthAccount) {
  selected.value = a
  balancesOpen.value = true
}

const months = computed(() => data.value?.months ?? [])
const kinds = computed(() => data.value?.kinds ?? [])
// Hides accounts without a balance or with 0. Those added by hand stay visible; this page is the only place to edit or delete them.
const accounts = computed(() => (data.value?.accounts ?? []).filter((a) => a.balance || a.isManual))
const hasEstimates = computed(() => months.value.some((m) => m.estimated))
const hasOtherCurrency = computed(() => accounts.value.some((a) => a.balance !== null && a.currency !== 'EUR'))
const emptyText = computed(() => (error.value ? 'Could not load net worth' : 'No balances yet. Run a sync to fetch them.'))

/** Change against the month-end `n` months back; null when history is shorter than that. */
function changeSince(n: number): number | null {
  const past = months.value.at(-1 - n)
  return past && data.value ? data.value.total - past.total : null
}
const monthChange = computed(() => changeSince(1))
const yearChange = computed(() => changeSince(12))

const change = (v: number | null) => (v === null ? '–' : formatMoney(v))
const tone = (v: number | null) => (v === null || v === 0 ? undefined : v < 0 ? 'neg' : 'pos')

const option = computed<EChartsOption>(() => {
  const all = months.value
  // The dashed line includes the known months next to estimated ones, so the two lines connect.
  const estimated = all.map((m, i) => (m.estimated || all[i - 1]?.estimated || all[i + 1]?.estimated ? m.total : null))
  const known = all.map((m) => (m.estimated ? null : m.total))
  const line = { type: 'line' as const, showSymbol: all.length < 3, itemStyle: { color: dark.value ? '#e4e4e7' : '#3f3f46' }, z: 3 }
  return {
    backgroundColor: 'transparent',
    tooltip: {
      trigger: 'axis',
      confine: mobile.value,
      formatter: (params) => {
        const m = all[(Array.isArray(params) ? params[0] : params)?.dataIndex ?? -1]
        if (!m) return ''
        const parts = kinds.value.length < 2 ? [] : kinds.value.map((k) => {
          const { label, color } = ASSET_KINDS[k.kind]
          return `<br/><span style="color:${color}">●</span> ${label}: ${formatMoney(k.values[all.indexOf(m)])}`
        })
        return `<b>${formatMonth(m.month)}</b>${m.estimated ? ' (estimated)' : ''}<br/>${formatMoney(m.total)}${parts.join('')}`
      },
    },
    legend: { bottom: 0, show: hasEstimates.value || kinds.value.length > 1 },
    grid: mobile.value ? { left: 52, right: 12, top: 16, bottom: kinds.value.length > 1 ? 72 : 50 } : { left: 90, right: 20, top: 20, bottom: 50 },
    xAxis: { type: 'category', boundaryGap: false, data: all.map((m) => formatMonth(m.month)) },
    yAxis: { type: 'value', axisLabel: { formatter: (v: number) => (mobile.value ? formatMoneyCompact(v) : formatMoney(v)) } },
    series: [
      // One colored band per kind, stacked up to the net worth line.
      ...kinds.value.map(({ kind, values }) => ({
        type: 'line' as const, name: ASSET_KINDS[kind].label, stack: 'kinds', stackStrategy: 'all' as const, data: values, symbol: 'none',
        itemStyle: { color: ASSET_KINDS[kind].color }, lineStyle: { width: 0 }, areaStyle: { opacity: 0.45 },
      })),
      ...(hasEstimates.value ? [{ ...line, name: 'Estimated', data: estimated, lineStyle: { type: 'dashed' as const } }] : []),
      { ...line, name: 'Net worth', data: known },
    ],
  }
})
</script>

<template>
  <div class="page">
  <div class="flex center between mb-3">
    <h1 class="page-title" style="margin: 0">Net worth</h1>
    <Button label="Add account" icon="pi pi-plus" @click="addAccount = true" />
  </div>

  <div class="tiles mb-3">
    <StatTile label="Net worth" :value="months.length ? formatMoney(data!.total) : '–'" :loading="firstLoad" />
    <StatTile label="This month" :value="change(monthChange)" :loading="firstLoad" :tone="tone(monthChange)" />
    <StatTile label="Last 12 months" :value="change(yearChange)" :loading="firstLoad" :tone="tone(yearChange)" />
  </div>

  <div class="card chart-card mb-3">
    <Skeleton v-if="firstLoad" class="chart" />
    <div v-else-if="!months.length" class="empty">{{ emptyText }}</div>
    <VChart v-else class="chart" :option="option" :theme="dark ? 'dark' : undefined" autoresize />
  </div>
  <p v-if="hasEstimates" class="small muted">
    Estimated months are worked out from your transactions. Select an account to add the balance from an old statement.
  </p>

  <div v-if="mobile" class="card list">
    <div v-if="!accounts.length" class="empty">{{ firstLoad ? 'Loading…' : 'No accounts' }}</div>
    <button v-for="a in accounts" :key="a.accountId" type="button" class="list-item between tappable" @click="openBalances(a)">
      <span style="min-width: 0">
        <strong class="truncate">{{ a.name }}</strong>
        <span class="small muted">{{ a.kind === 'Cash' ? a.bankName : ASSET_KINDS[a.kind].label }}{{ a.balanceDate ? ` · ${formatDate(a.balanceDate)}` : '' }}</span>
      </span>
      <span v-if="a.balance !== null" class="amount">{{ formatMoney(a.balance, a.currency) }}</span>
      <span v-else class="small muted nowrap">No balance</span>
    </button>
  </div>
  <div v-else class="card" style="padding: 0">
    <DataTable :value="accounts" :loading="firstLoad" size="small" data-key="accountId">
      <template #empty><div class="empty">No accounts</div></template>
      <Column header="Account" field="name" />
      <Column header="Bank" field="bankName" />
      <Column header="Type"><template #body="{ data: a }">{{ ASSET_KINDS[a.kind as AssetKind].label }}</template></Column>
      <Column header="Balance date"><template #body="{ data: a }">{{ formatDate(a.balanceDate) }}</template></Column>
      <Column header="Balance" body-class="right" header-class="right">
        <template #body="{ data: a }">
          <span v-if="a.balance !== null">{{ formatMoney(a.balance, a.currency) }}</span>
          <span v-else class="muted">No balance</span>
        </template>
      </Column>
      <Column body-class="right" style="width: 8rem">
        <template #body="{ data: a }">
          <Button label="Balances" size="small" text :aria-label="`Balances of ${a.name}`" @click="openBalances(a)" />
        </template>
      </Column>
    </DataTable>
  </div>
  <div v-if="holdings?.length" class="card mt-3" style="padding: 0">
    <div v-if="mobile" class="list">
      <div v-for="h in holdings" :key="h.isin" class="list-item between">
        <span style="min-width: 0">
          <strong class="truncate">{{ h.name }}</strong>
          <span class="small muted">{{ h.quantity }} × {{ formatMoney(h.price) }}</span>
        </span>
        <span class="amount">{{ formatMoney(h.value) }}</span>
      </div>
    </div>
    <DataTable v-else :value="holdings" size="small" data-key="isin">
      <Column header="Investment" field="name" />
      <Column header="Shares" field="quantity" body-class="right" header-class="right" />
      <Column header="Price" body-class="right" header-class="right">
        <template #body="{ data: h }"><span :title="formatDate(h.priceDate)">{{ formatMoney(h.price) }}</span></template>
      </Column>
      <Column header="Paid" body-class="right" header-class="right"><template #body="{ data: h }">{{ formatMoney(h.paid) }}</template></Column>
      <Column header="Value" body-class="right" header-class="right"><template #body="{ data: h }">{{ formatMoney(h.value) }}</template></Column>
      <Column header="Result" body-class="right" header-class="right">
        <template #body="{ data: h }"><span :class="tone(h.value - h.paid)">{{ formatMoney(h.value - h.paid) }}</span></template>
      </Column>
    </DataTable>
  </div>
  <p v-if="hasOtherCurrency" class="small muted">Accounts in another currency are not part of the total.</p>

  <ManualAccountDialog v-model:visible="addAccount" @saved="run" />
  <BalancesDialog v-model:visible="balancesOpen" :account="selected" @changed="run" />
  </div>
</template>

<style scoped>
/* Same layout as SavingsView: the chart fills the viewport below the tiles, absolutely positioned inside its card. */
.page { display: flex; flex-direction: column; min-height: 100%; }
.chart-card { flex: 1; min-height: 24rem; position: relative; }
.chart-card .chart { position: absolute; inset: 1rem; height: auto; width: auto; }
.chart-card .empty { position: absolute; inset: 1rem; display: flex; align-items: center; justify-content: center; }
@media (max-width: 800px) {
  .chart-card { flex: none; min-height: 22rem; }
  .chart-card .chart { inset: .5rem; }
}
</style>
