<script setup lang="ts">
import Skeleton from 'primevue/skeleton'
import { computed, onMounted, watch } from 'vue'
import { getExpenses, getIncome } from '@/api/analytics'
import { VChart, type EChartsOption } from '@/charts'
import FilterBar from '@/components/FilterBar.vue'
import StatTile from '@/components/StatTile.vue'
import { useAsync, useDark } from '@/composables'
import { useFilterStore } from '@/stores/filter'
import { useLookupStore } from '@/stores/lookups'
import { groupByClass, OTHER_THRESHOLD, splitFlow } from '@/utils/cashflow'
import { categoryColor, formatMoney, formatPercent } from '@/utils/format'

const filter = useFilterStore()
const lookups = useLookupStore()
const dark = useDark()

const { data, loading, run } = useAsync(async () => {
  const [income, expenses] = await Promise.all([getIncome(filter.apiFilter), getExpenses(filter.apiFilter)])
  return { income, expenses }
})
onMounted(run)
watch(() => filter.apiFilter, run, { deep: true })

interface Bucket { key: string; name: string; categoryId: number | null; total: number }

// Categories under this share of their side are folded into one "Other" node so the diagram stays readable.
const fold = (buckets: Bucket[], side: string): Bucket[] => {
  const total = buckets.reduce((s, b) => s + b.total, 0)
  const big = buckets.filter((b) => b.total >= total * OTHER_THRESHOLD)
  const small = buckets.filter((b) => b.total < total * OTHER_THRESHOLD && b.total > 0)
  if (small.length <= 1) return buckets.filter((b) => b.total > 0).sort((a, b) => b.total - a.total)
  const other: Bucket = {
    key: `other-${side}`,
    name: `Other ${side} (${small.length})`,
    categoryId: null,
    total: small.reduce((s, b) => s + b.total, 0),
  }
  return [...big, other].sort((a, b) => b.total - a.total)
}

const incomeCategories = computed<Bucket[]>(() => {
  const byKey = new Map<string, Bucket>()
  for (const m of data.value?.income.months ?? []) {
    for (const c of m.byCategory) {
      const b = byKey.get(c.code) ?? { key: c.code, name: c.name, categoryId: c.categoryId, total: 0 }
      b.total += c.total
      byKey.set(c.code, b)
    }
  }
  return [...byKey.values()]
})
const incomeBuckets = computed(() => fold(incomeCategories.value, 'income'))
// Income categories that cost more than they brought in, such as taxes: paid out of Income.
const deductions = computed(() => incomeCategories.value.filter((b) => b.total < 0))

// Income names carry a trailing space, so reserve those (and the fixed nodes) before naming expense nodes.
const expenseClasses = computed(() =>
  groupByClass(data.value?.expenses.categories ?? [], [
    'Income', 'Spent', 'Savings', 'Deficit', 'Refunds', ...[...incomeBuckets.value, ...deductions.value].map((b) => `${b.name} `),
  ]),
)

const totalIncome = computed(() => data.value?.income.total ?? 0)
const totalExpenses = computed(() => data.value?.expenses.total ?? 0)
// Categories refunded more than they cost have no outgoing flow; together they feed Spent instead.
const refunds = computed(() => (data.value?.expenses.categories ?? []).reduce((s, c) => s + Math.max(-c.total, 0), 0))
const savings = computed(() => totalIncome.value - totalExpenses.value)
const rate = computed(() => (totalIncome.value > 0 ? savings.value / totalIncome.value : 0))
const hasData = computed(() => incomeBuckets.value.length + expenseClasses.value.length > 0)

const colorOf = (b: Bucket, fallback: string) =>
  b.categoryId === null && b.key.startsWith('other-')
    ? fallback
    : categoryColor({ id: b.categoryId, color: b.categoryId === null ? undefined : lookups.categoryById.get(b.categoryId)?.color })

const option = computed<EChartsOption>(() => {
  const nodes: { name: string; itemStyle?: { color: string }; depth?: number }[] = []
  const links: { source: string; target: string; value: number }[] = []
  // Five columns: income categories -> Income (+ Deficit beside it) -> Spent / Savings -> classes -> expense categories.
  // Income shows what came in; Spent shows what went out, fed by Refunds, Income and, when short, by Deficit.
  const INCOME = 'Income'
  const SPENT = 'Spent'

  for (const b of incomeBuckets.value) {
    nodes.push({ name: `${b.name} `, itemStyle: { color: colorOf(b, '#9aa0a6') }, depth: 0 }) // trailing space: income side name must differ from an expense category with the same label
    links.push({ source: `${b.name} `, target: INCOME, value: b.total })
  }
  for (const b of deductions.value) {
    nodes.push({ name: `${b.name} `, itemStyle: { color: colorOf(b, '#9aa0a6') }, depth: 2 })
    links.push({ source: INCOME, target: `${b.name} `, value: -b.total })
  }
  nodes.push({ name: INCOME, itemStyle: { color: '#59a14f' }, depth: 1 })
  nodes.push({ name: SPENT, itemStyle: { color: '#e15759' }, depth: 2 })

  const flow = splitFlow(totalIncome.value, totalExpenses.value, refunds.value)
  if (refunds.value > 0) nodes.push({ name: 'Refunds', itemStyle: { color: '#76b7b2' }, depth: 1 })
  if (flow.deficit > 0) nodes.push({ name: 'Deficit', itemStyle: { color: '#b07aa1' }, depth: 1 })
  if (flow.incomeToSavings + flow.refundsToSavings > 0) nodes.push({ name: 'Savings', itemStyle: { color: '#4e79a7' }, depth: 2 })
  links.push(
    ...[
      { source: INCOME, target: SPENT, value: flow.incomeToSpent },
      { source: 'Refunds', target: SPENT, value: flow.refundsToSpent },
      { source: 'Deficit', target: SPENT, value: flow.deficit },
      { source: INCOME, target: 'Savings', value: flow.incomeToSavings },
      { source: 'Refunds', target: 'Savings', value: flow.refundsToSavings },
    ].filter((l) => l.value > 0),
  )

  for (const g of expenseClasses.value) {
    nodes.push({ name: g.node, itemStyle: { color: lookups.classColor(g.classId) }, depth: 3 })
    links.push({ source: SPENT, target: g.node, value: g.total })
    for (const b of g.children) {
      nodes.push({ name: b.node, itemStyle: { color: colorOf(b, '#9aa0a6') }, depth: 4 })
      links.push({ source: g.node, target: b.node, value: b.total })
    }
  }

  return {
    backgroundColor: 'transparent',
    tooltip: {
      trigger: 'item',
      formatter: (p) => {
        const param = p as { dataType?: string; name?: string; value?: number; data?: { source?: string; target?: string } }
        if (param.dataType === 'edge') {
          const share = totalIncome.value > 0 ? ` · ${formatPercent((param.value ?? 0) / totalIncome.value)} of income` : ''
          return `${param.data?.source?.trim()} → ${param.data?.target}<br/><b>${formatMoney(param.value ?? 0)}</b>${share}`
        }
        return `${param.name?.trim()}<br/><b>${formatMoney(param.value ?? 0)}</b>`
      },
    },
    series: [{
      type: 'sankey',
      layout: 'none',
      nodeAlign: 'justify',
      nodeGap: 10,
      nodeWidth: 18,
      left: 10, right: 130, top: 10, bottom: 10,
      emphasis: { focus: 'adjacency' },
      lineStyle: { color: 'gradient', curveness: 0.5, opacity: 0.35 },
      label: { formatter: (p) => `${String((p as { name: string }).name).trim()}  ${formatMoney(Number((p as { value?: number }).value ?? 0))}` },
      data: nodes,
      links,
    }],
  }
})
</script>

<template>
  <div class="page">
    <h1 class="page-title">Cash flow</h1>
    <FilterBar />

    <div class="tiles mb-3">
      <StatTile label="Income" :value="formatMoney(totalIncome)" :loading="loading" tone="pos" />
      <StatTile label="Expenses" :value="formatMoney(totalExpenses)" :loading="loading" tone="neg" />
      <StatTile label="Savings" :value="formatMoney(savings)" :loading="loading" :tone="savings < 0 ? 'neg' : 'pos'" />
      <StatTile label="Savings rate" :value="formatPercent(rate)" :loading="loading" />
    </div>

    <p class="swipe-hint muted small"><i class="pi pi-arrows-h" /> Swipe sideways to follow the flow</p>
    <div class="card chart-card">
      <Skeleton v-if="loading" class="chart" />
      <div v-else-if="!hasData" class="empty">No transactions in this range</div>
      <VChart v-else class="chart" :option="option" :theme="dark ? 'dark' : undefined" autoresize />
    </div>
  </div>
</template>

<style scoped>
.page { display: flex; flex-direction: column; height: 100%; min-height: 0; }
.chart-card { flex: 1; min-height: 24rem; display: flex; flex-direction: column; }
.chart-card .chart { flex: 1; height: auto; min-height: 20rem; }
.swipe-hint { display: none; }
/* Five sankey columns do not fit a phone: keep the desktop proportions and let the card scroll sideways. */
@media (max-width: 800px) {
  .page { height: auto; }
  .swipe-hint { display: block; margin: 0 0 .5rem; }
  .chart-card { flex: none; overflow-x: auto; overscroll-behavior-x: contain; }
  .chart-card .chart { flex: none; width: 52rem; height: 32rem; }
}
</style>
