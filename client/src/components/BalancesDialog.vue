<script setup lang="ts">
import Button from 'primevue/button'
import DatePicker from 'primevue/datepicker'
import Dialog from 'primevue/dialog'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import { useConfirm } from 'primevue/useconfirm'
import { computed, ref, watch } from 'vue'
import { deleteAccount, deleteBalance, listBalances, setBalance, setLinkedIbans } from '@/api/accounts'
import type { NetWorthAccount } from '@/api/types'
import { useAsync } from '@/composables'
import { useLookupStore } from '@/stores/lookups'
import { formatDate, formatMoney, toIsoDate } from '@/utils/format'

/** Known balances of one account; the user adds old statements or keeps a manual account up to date. */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ account: NetWorthAccount | null }>()
const emit = defineEmits<{ changed: [] }>()

const confirm = useConfirm()
const lookups = useLookupStore()
const { data: balances, loading, run } = useAsync(() => listBalances(props.account!.accountId))
const today = new Date()
const date = ref<Date | null>(null)
const amount = ref<number | null>(null)
const saving = ref(false)
const ibans = ref('')
const savedIbans = ref('')

watch(visible, (v) => {
  if (!v) return
  balances.value = null
  date.value = props.account?.isManual ? new Date() : null
  amount.value = null
  ibans.value = savedIbans.value = (props.account?.linkedIbans ?? []).join(', ')
  void run()
})

const existing = computed(() => balances.value?.find((b) => date.value && b.date === toIsoDate(date.value)))
const reported = computed(() => existing.value?.isManual === false)

async function change(action: () => Promise<unknown>): Promise<boolean> {
  saving.value = true
  try {
    await action()
    emit('changed')
    return true
  } catch {
    return false // toasted
  } finally {
    saving.value = false
  }
}

async function add() {
  if (!date.value || amount.value === null || reported.value) return
  if (await change(() => setBalance(props.account!.accountId, toIsoDate(date.value!), amount.value!))) {
    date.value = null
    amount.value = null
    await run()
  }
}
async function saveIbans() {
  if (await change(() => setLinkedIbans(props.account!.accountId, ibans.value.split(/[,;]/)))) savedIbans.value = ibans.value
}
async function remove(day: string) {
  if (await change(() => deleteBalance(props.account!.accountId, day))) await run()
}
function removeAccount() {
  const account = props.account!
  confirm.require({
    header: `Delete ${account.name}?`,
    message: 'The account and all its balances are deleted. This cannot be undone.',
    icon: 'pi pi-exclamation-triangle',
    acceptProps: { severity: 'danger', label: 'Delete' },
    rejectProps: { text: true, label: 'Cancel' },
    accept: async () => {
      if (!(await change(() => deleteAccount(account.accountId)))) return
      visible.value = false
      void lookups.reloadAccounts()
    },
  })
}
</script>

<template>
  <Dialog v-model:visible="visible" modal :header="account?.name ?? 'Balances'" :style="{ width: '28rem' }">
    <p class="small muted hint">
      {{ account?.isManual && account.kind !== 'Cash'
        ? 'Add a new value now and then. Months in between are filled in, and it counts as 0 before the first value.'
        : account?.isManual
        ? 'Add the balance now and then, for example after interest. Months in between are filled in.'
        : 'Add the balance from an old statement to correct the estimated history around and before that date.' }}
    </p>
    <form class="add" @submit.prevent="add">
      <DatePicker v-model="date" date-format="dd/mm/yy" :max-date="today" show-icon fluid placeholder="Date" aria-label="Date" />
      <InputNumber v-model="amount" mode="currency" :currency="account?.currency ?? 'EUR'" locale="nl-BE" fluid placeholder="Balance" aria-label="Balance" />
      <Button type="submit" :label="existing ? 'Replace' : 'Add'" :loading="saving" :disabled="!date || amount === null || reported" />
    </form>
    <p v-if="reported" class="small muted">The bank already reported a balance for this date.</p>

    <div class="list balances">
      <div v-if="!balances?.length" class="empty">{{ loading ? 'Loading…' : 'No balances yet' }}</div>
      <div v-for="b in balances" :key="b.date" class="balance">
        <span>{{ formatDate(b.date) }} <span class="small muted">{{ b.isManual ? 'added by you' : 'from bank' }}</span></span>
        <span class="amount">{{ formatMoney(b.amount, account?.currency) }}</span>
        <Button v-if="b.isManual" icon="pi pi-trash" text rounded size="small" severity="secondary" :disabled="saving"
          :aria-label="`Delete balance of ${formatDate(b.date)}`" @click="remove(b.date)" />
        <span v-else />
      </div>
    </div>
    <form v-if="account?.isManual && account.kind !== 'RealEstate'" class="ibans" @submit.prevent="saveIbans">
      <label for="bd-ibans">IBAN</label>
      <InputText id="bd-ibans" v-model="ibans" fluid placeholder="BE68 5390 0754 7034" aria-describedby="bd-ibans-hint" />
      <Button type="submit" label="Save" severity="secondary" :loading="saving" :disabled="ibans === savedIbans" />
      <p id="bd-ibans-hint" class="small muted">Transfers between this IBAN and your other accounts update the balance. Use a comma for more than one.</p>
    </form>
    <template #footer>
      <Button v-if="account?.isManual" label="Delete account" icon="pi pi-trash" severity="danger" text style="margin-right: auto" @click="removeAccount" />
      <Button label="Close" text @click="visible = false" />
    </template>
  </Dialog>
</template>

<style scoped>
.hint { margin-top: 0; }
.add { display: grid; grid-template-columns: 1fr 1fr auto; gap: .5rem; }
.ibans { display: grid; grid-template-columns: auto 1fr auto; align-items: center; gap: .5rem; margin-top: 1rem; }
.ibans p { grid-column: 1 / -1; margin: 0; }
.balances { margin-top: 1rem; max-height: 20rem; overflow: auto; }
.balance { display: grid; grid-template-columns: 1fr auto 2.25rem; align-items: center; gap: .5rem; min-height: 2.5rem; }
.balance + .balance { border-top: 1px solid var(--p-content-border-color); }
@media (max-width: 800px) {
  .add { grid-template-columns: 1fr 1fr; }
  .add > :last-child { grid-column: 1 / -1; }
}
</style>
