# BankSync V2 architecture

```
v2/
  src/BS2.Domain          entities + enums + CategorySeed. No dependencies.
  src/BS2.Application     abstractions (IAppDbContext, IBankingProvider, ITransactionClassifier, ...),
                          options, pure rules (TransactionRules, Iban), use-case services per feature folder.
  src/BS2.Infrastructure  EF Core (Npgsql, snake_case, schema "banksync"), AES-GCM field encryption,
                          Enable Banking client, OpenAI classifier, SMTP mail, Excel import.
  src/BS2.Api             minimal API endpoints per feature, Auth0 JWT, allow-list, background sync worker,
                          serves the built Vue app from wwwroot.
  tests/BS2.Tests         xUnit. Pure unit tests; EF InMemory where a DbContext is unavoidable. No Testcontainers.
  client/                 Vue 3 + Vite + TS + Pinia + Router + PrimeVue + ECharts + @auth0/auth0-vue.
```

## Conventions

- One `DependencyInjection`-style extension method per feature folder (`AddEnableBanking`, `AddClassification`, `AddSync`, ...). `Program.cs` composes them.
- Application services are plain classes registered scoped. No MediatR.
- Every query filters on `ICurrentUser.UserId`. Background work uses `StaticCurrentUser`.
- Timestamps are UTC `DateTime`; transaction dates are `DateOnly`.
- `[Encrypted]` string properties are encrypted by a model-wide EF value converter. Never filter on them in SQL; look up via a hash column (`Account.IdentifierHash`) or filter in memory.
- Enum columns are stored as strings.
- Tests live in `tests/BS2.Tests/<Feature>/`. Hand-written fakes, no mocking library.

## Encryption at rest

`AesGcmFieldEncryptor`: AES-256-GCM, random nonce per value, format `enc:v1:<base64>`. Key from `Encryption:MasterKey` (base64, 32 bytes). `Hash` = HMAC-SHA256 under an HKDF-derived subkey.
Plain columns: amount, currency, dates, category, reimbursed, external ids, bank names. Encrypted: counterparty, description, raw payloads, IBANs, session/account ids, prompts, URLs.

## Classification

`TransactionClassificationService` loads the user's classified transactions and groups into memory once per scope (fields are encrypted, so no SQL matching). `TransactionHistory` then:
1. skips the model when at least 2 earlier transactions with the same IBAN or counterparty name agree (90%+) and no group is in play;
2. otherwise picks the 15 most similar earlier transactions (same IBAN, then shared words weighted by IDF) as examples, plus candidate groups (a member within 30 days, or the same counterparty).
`OpenAiTransactionClassifier` asks the chat model for strict JSON (category enum, confidence, alternatives, group number). Group suggestions are stored on the run and shown in the UI; never applied automatically.

## Net worth

`account_balances` holds known balances (key account + date). The sync stores one per account per day: scheduled runs fetch it once a day, manual runs always. The user adds others by hand (`is_manual`): old statements, or accounts without a bank (`BankProvider.Manual`, e.g. savings).

`NetWorthCalculator` fills the days in between from the transactions. After the last known balance it adds them, before the first it walks back. Between two known balances, whatever the transactions do not explain is spread evenly over the days, so a missing transaction does not show as a jump.

`NetWorthService` moves some transactions to another account's history first: Excel accounts to the real account at the same bank, and cards or wallets that only pay out (Mastercard, PayPal) to the main account, because the workbook lists those purchases instead of their settlement.

A manual account can have linked IBANs (`accounts.linked_ibans`). A transaction on another account with one of them as counterparty then counts for the manual account too, with the opposite sign. Nothing is stored for it, so editing the transaction corrects both. Interest still needs a balance entered by hand.

Every account has a kind (`AssetKind`: cash, real estate, investment); the chart shows one color per kind. Real estate and investments count as 0 before their first known value, because they were not owned yet. Cash walks back instead.

## Investments

`InvestmentService` keeps one Degiro account. Its trades (from Degiro's Transactions.csv) are stored encrypted in `accounts.portfolio_json`; its value is shares times the daily price. Each scheduled or manual sync fetches the prices again and rebuilds every month-end balance plus today's, so `NetWorthCalculator` needs nothing special. Balances entered by hand are kept.

Prices come from Yahoo Finance by ISIN (`YahooPriceProvider`), converted to EUR. Prices that differ more than 5% on average from what was paid are not trusted; the last trade price is used instead. When the source is unreachable, the stored values stay as they are. Uninvested cash at Degiro is not in the file and not counted.

## Income / expense rules

The category's kind decides the side, never the sign (`AnalyticsCalculator`). Only `Income` categories are income. All other rows, uncategorized ones too, are expenses; money received there is subtracted, so a category can be negative in a month. `Transfer` never counts. Income minus expenses is always the savings. Reimbursed rows are included unless the filter excludes them.
