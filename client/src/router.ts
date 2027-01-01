import { authGuard } from '@auth0/auth0-vue'
import { createRouter, createWebHistory } from 'vue-router'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', redirect: '/expenses' },
    { path: '/expenses', name: 'expenses', component: () => import('@/views/ExpensesView.vue') },
    { path: '/income', name: 'income', component: () => import('@/views/MonthlyView.vue'), props: { kind: 'income' } },
    { path: '/monthly', name: 'monthly', component: () => import('@/views/MonthlyView.vue'), props: { kind: 'expenses' } },
    { path: '/yearly', name: 'yearly', component: () => import('@/views/YearlyView.vue') },
    { path: '/savings', name: 'savings', component: () => import('@/views/SavingsView.vue') },
    { path: '/net-worth', name: 'net-worth', component: () => import('@/views/NetWorthView.vue') },
    { path: '/cashflow', name: 'cashflow', component: () => import('@/views/CashFlowView.vue') },
    { path: '/transactions', name: 'transactions', component: () => import('@/views/TransactionsView.vue') },
    { path: '/banks', name: 'banks', component: () => import('@/views/BanksView.vue') },
    { path: '/degiro', name: 'degiro', component: () => import('@/views/DegiroView.vue') },
    { path: '/edenred', name: 'edenred', component: () => import('@/views/EdenredView.vue') },
    { path: '/settings', name: 'settings', component: () => import('@/views/SettingsView.vue') },
  ],
})

router.beforeEach(authGuard)
