<script setup lang="ts">
import Button from 'primevue/button'
import DatePicker from 'primevue/datepicker'
import Dialog from 'primevue/dialog'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import { computed, ref, watch } from 'vue'
import { createManualAccount } from '@/api/accounts'
import { useLookupStore } from '@/stores/lookups'
import { toIsoDate } from '@/utils/format'

/** Adds an account without a bank connection, such as a savings account. */
const visible = defineModel<boolean>('visible', { required: true })
const emit = defineEmits<{ saved: [] }>()

const lookups = useLookupStore()
const today = new Date()
const name = ref('')
const bankName = ref('')
const amount = ref<number | null>(null)
const date = ref<Date | null>(null)
const openedOn = ref<Date | null>(null)
const saving = ref(false)

watch(visible, (v) => {
  if (!v) return
  name.value = ''
  bankName.value = ''
  amount.value = null
  date.value = new Date()
  openedOn.value = null
})

const openedTooLate = computed(() => !!openedOn.value && !!date.value && toIsoDate(openedOn.value) >= toIsoDate(date.value))
const valid = computed(() => !!name.value.trim() && !!date.value && amount.value !== null && !openedTooLate.value)

async function save() {
  if (!valid.value) return
  saving.value = true
  try {
    await createManualAccount({
      name: name.value.trim(),
      bankName: bankName.value.trim() || null,
      date: toIsoDate(date.value!),
      amount: amount.value!,
      openedOn: openedOn.value ? toIsoDate(openedOn.value) : null,
    })
    void lookups.reloadAccounts()
    emit('saved')
    visible.value = false
  } catch {
    // toasted
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <Dialog v-model:visible="visible" modal header="Add account" :style="{ width: '28rem' }">
    <div class="form">
      <label for="ma-name">Name</label>
      <InputText id="ma-name" v-model="name" maxlength="128" fluid autofocus placeholder="Savings account" />
      <label for="ma-bank">Bank</label>
      <InputText id="ma-bank" v-model="bankName" maxlength="128" fluid placeholder="Optional" />
      <label for="ma-amount">Balance</label>
      <InputNumber v-model="amount" input-id="ma-amount" mode="currency" currency="EUR" locale="nl-BE" fluid />
      <label for="ma-date">On</label>
      <DatePicker v-model="date" input-id="ma-date" date-format="dd/mm/yy" :max-date="today" show-icon fluid />
      <label for="ma-opened">Opened on</label>
      <DatePicker v-model="openedOn" input-id="ma-opened" date-format="dd/mm/yy" :max-date="today" show-icon fluid placeholder="Optional" />
    </div>
    <p class="small" :class="openedTooLate ? 'neg' : 'muted'">
      {{ openedTooLate
        ? 'The opening date must be before the balance date.'
        : 'With an opening date the history grows from zero on that day. Without one, older months count the balance above.' }}
    </p>
    <template #footer>
      <Button label="Cancel" text @click="visible = false" />
      <Button label="Save" :loading="saving" :disabled="!valid" @click="save" />
    </template>
  </Dialog>
</template>

<style scoped>
.form { display: grid; grid-template-columns: 6rem 1fr; gap: .75rem 1rem; align-items: center; }
</style>
