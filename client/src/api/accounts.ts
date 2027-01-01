import { api } from './client'
import type { AccountBalance, AccountDto, DateString, Guid, ManualAccountBody, UpdateAccountBody } from './types'

export const listAccounts = () => api<AccountDto[]>('/accounts')
export const updateAccount = (id: Guid, body: UpdateAccountBody) =>
  api<AccountDto>(`/accounts/${id}`, { method: 'PUT', body })
export const createManualAccount = (body: ManualAccountBody) => api<AccountDto>('/accounts/manual', { method: 'POST', body })
/** Manual accounts only. */
export const deleteAccount = (id: Guid) => api<void>(`/accounts/${id}`, { method: 'DELETE' })
export const setLinkedIbans = (id: Guid, ibans: string[]) => api<void>(`/accounts/${id}/linked-ibans`, { method: 'PUT', body: { ibans } })
export const listBalances = (id: Guid) => api<AccountBalance[]>(`/accounts/${id}/balances`)
export const setBalance = (id: Guid, date: DateString, amount: number) =>
  api<void>(`/accounts/${id}/balances/${date}`, { method: 'PUT', body: { amount } })
export const deleteBalance = (id: Guid, date: DateString) => api<void>(`/accounts/${id}/balances/${date}`, { method: 'DELETE' })
